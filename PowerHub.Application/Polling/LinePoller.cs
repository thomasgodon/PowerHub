using System.Globalization;
using Microsoft.Extensions.Logging;
using PowerHub.Application.Board;
using PowerHub.Application.Health;
using PowerHub.Application.Lines;
using PowerHub.Application.Meters;
using PowerHub.Domain;

namespace PowerHub.Application.Polling;

/// <summary>
/// Reads the meters of one line, round after round, and writes what it finds on the board.
/// <para>
/// A line is one bus: the meters are asked one after another, one request at a time, and this
/// loop is the only thing that talks to the line. Lines share nothing; each has its own poller
/// and they run side by side.
/// </para>
/// <para>
/// A <b>round</b> gives every meter a turn, in configuration order. A meter's trouble is
/// recorded for that meter and never ends the round. Rounds start one <c>PollInterval</c> apart;
/// a round that took longer is followed by the next one at once.
/// </para>
/// <para>
/// By default every block of a meter is read every round. With a <c>SlowPollInterval</c> longer
/// than the poll interval, a meter's <b>fast</b> blocks are read every round and its <b>slow</b>
/// blocks once per <c>SlowPollInterval</c>, by at most one meter per round, and their values are
/// carried in every reading in between. That is for a slow serial line: at a low baud rate a
/// full read of one meter takes most of a second by itself. A meter that is reached for the
/// first time, or again after being unavailable, reads everything.
/// </para>
/// <para>
/// A meter that did not answer in <see cref="RoundsUntilUnavailable"/> rounds in a row is
/// <b>unavailable</b>. From then on it is asked once per <c>OfflineRetryInterval</c> instead of
/// every round, so that a meter that is switched off costs the line one timeout now and then
/// instead of one per round. Its first answer makes it available again at once.
/// </para>
/// </summary>
internal sealed class LinePoller
{
    /// <summary>How many rounds in a row a meter may stay silent before it is unavailable.</summary>
    internal const int RoundsUntilUnavailable = 3;

    private static readonly TimeSpan FirstBackOff = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LongestBackOff = TimeSpan.FromSeconds(30);

    private readonly LineInfo _line;
    private readonly TimeSpan _offlineRetryInterval;
    private readonly TimeSpan _slowInterval;

    /// <summary>No slow interval, or one no longer than the poll interval: there is no fast and slow.</summary>
    private readonly bool _everyBlockEveryRound;

    private readonly ILineClient _client;
    private readonly MeterBoard _board;
    private readonly TimeProvider _time;
    private readonly HubHeartbeat _heartbeat;
    private readonly ILogger _logger;
    private readonly PolledMeter[] _meters;
    private readonly OverrunMonitor _overruns;

    /// <summary><c>null</c> until the first attempt; then whether the connection worked in the last round that used it.</summary>
    private bool? _connected;

    /// <summary>How many rounds in a row found the line down.</summary>
    private int _roundsDown;

    private string? _loggedRoundError;

    public LinePoller(LineLayout line, ILineClient client, MeterBoard board, TimeProvider time, HubHeartbeat heartbeat, ILogger logger)
    {
        _line = line.Info;
        _offlineRetryInterval = line.Options.OfflineRetryInterval;
        _slowInterval = line.Options.SlowPollInterval ?? _line.PollInterval;
        _everyBlockEveryRound = _slowInterval <= _line.PollInterval;
        _client = client;
        _board = board;
        _time = time;
        _heartbeat = heartbeat;
        _logger = logger;
        _meters = [.. line.Meters.Select(meter => new PolledMeter(meter))];
        _overruns = new OverrunMonitor(_line.PollInterval);
    }

    /// <summary>Runs rounds until cancelled, then closes the connection. Never throws.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var started = _time.GetTimestamp();

                // Every round, also while the line is down: a gateway that is offline is not a hub that hangs.
                _heartbeat.Beat(_line.Name);

                try
                {
                    await RunRoundAsync(cancellationToken).ConfigureAwait(false);
                    _loggedRoundError = null;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception e)
                {
                    // A defect. The line must keep being read all the same.
                    if (_loggedRoundError != e.Message)
                    {
                        _loggedRoundError = e.Message;
                        _logger.LogError(e, "Line {Line}: a round failed unexpectedly; polling continues", _line.Name);
                    }
                }

                var wait = DelayUntilNextRound(_time.GetElapsedTime(started));
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, _time, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    // The next round starts at once, but never without letting go of the thread.
                    await Task.Yield();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
        finally
        {
            await _client.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// How long to wait after a round that took <paramref name="roundDuration"/>: until one poll
    /// interval after its start, or, while the line is down, until the back-off (1, 2, 4 … 30
    /// seconds) has passed if that is longer.
    /// </summary>
    internal TimeSpan DelayUntilNextRound(TimeSpan roundDuration)
    {
        var fromStart = _line.PollInterval;
        if (_roundsDown > 0 && BackOff(_roundsDown) > fromStart)
        {
            fromStart = BackOff(_roundsDown);
        }

        return fromStart > roundDuration ? fromStart - roundDuration : TimeSpan.Zero;
    }

    internal static TimeSpan BackOff(int roundsDown)
    {
        if (roundsDown <= 0)
        {
            return TimeSpan.Zero;
        }

        // 1, 2, 4, 8, 16, then 30 seconds for ever.
        return roundsDown > 5
            ? LongestBackOff
            : TimeSpan.FromTicks(Math.Min(LongestBackOff.Ticks, FirstBackOff.Ticks << (roundsDown - 1)));
    }

    /// <summary>One round over the line's meters.</summary>
    internal async Task RunRoundAsync(CancellationToken cancellationToken)
    {
        var started = _time.GetTimestamp();
        string? lineProblem = null;
        var reached = false;
        var slowReader = ChooseSlowReader(started);

        foreach (var meter in _meters)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Per meter as well: a round over many silent meters is long, but it moves.
            _heartbeat.Beat(_line.Name);

            if (lineProblem is not null)
            {
                // The line is down: this meter fails too, without waiting for a timeout of its own.
                RecordNoAnswer(meter, lineProblem, attemptStarted: null);
                continue;
            }

            if (!IsDue(meter))
            {
                continue;
            }

            var readSlow = _everyBlockEveryRound || meter.ReadEverything || ReferenceEquals(meter, slowReader);
            var blocks = meter.BlocksFor(readSlow);
            if (blocks.Count == 0)
            {
                // A meter type without fast blocks, in a round that is not its slow one.
                continue;
            }

            var attemptStarted = _time.GetTimestamp();
            try
            {
                var connectionProblem = await TakeTurnAsync(meter, blocks, readSlow ? started : null, attemptStarted, cancellationToken)
                    .ConfigureAwait(false);
                if (connectionProblem is null)
                {
                    reached = true;
                }
                else
                {
                    lineProblem = connectionProblem;
                }

                meter.LoggedError = null;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                // A defect in a driver or here. Recorded for this meter; the round goes on.
                if (meter.LoggedError != e.Message)
                {
                    meter.LoggedError = e.Message;
                    _logger.LogError(
                        e, "{Meter} (line {Line}): reading failed unexpectedly", meter.Info.Key, _line.Name);
                }

                RecordNoAnswer(meter, $"error: {e.Message}", attemptStarted);
            }
        }

        CompleteRound(_time.GetElapsedTime(started), lineProblem, reached);
    }

    /// <summary>
    /// Whether a meter gets a turn this round: always, except an unavailable meter that was
    /// asked less than an <c>OfflineRetryInterval</c> ago.
    /// </summary>
    private bool IsDue(PolledMeter meter)
        => !meter.Unavailable
           || meter.LastSilentAttempt is not { } last
           || _time.GetElapsedTime(last) >= _offlineRetryInterval;

    /// <summary>
    /// The one meter whose slow blocks are read this round, if any: the one that has waited
    /// longest among those whose slow interval has passed. One per round, so that the extra
    /// requests are spread over the rounds instead of landing in one; the longest wait first, so
    /// that on a line with more meters than rounds in a slow interval every meter gets its turn.
    /// </summary>
    private PolledMeter? ChooseSlowReader(long roundStarted)
    {
        if (_everyBlockEveryRound)
        {
            return null;
        }

        // Rounds start an interval apart, give or take the scheduling of a timer. Half a round
        // of tolerance keeps "every ten rounds" from becoming "every eleven" over a millisecond.
        var due = _slowInterval - TimeSpan.FromTicks(_line.PollInterval.Ticks / 2);

        PolledMeter? chosen = null;
        foreach (var meter in _meters)
        {
            if (!IsDue(meter))
            {
                continue;
            }

            if (meter.ReadEverything || meter.LastSlowRound is not { } last)
            {
                // A meter that reads everything this round is this round's extra work.
                return null;
            }

            if (_time.GetElapsedTime(last, roundStarted) >= due
                && (chosen is null || last < chosen.LastSlowRound))
            {
                chosen = meter;
            }
        }

        return chosen;
    }

    /// <summary>
    /// Reads the blocks of one meter that are due and stores the result.
    /// </summary>
    /// <param name="meter">The meter.</param>
    /// <param name="blocks">The blocks to read this round.</param>
    /// <param name="slowRound">When the slow blocks are among them: the start of this round.</param>
    /// <param name="attemptStarted">When this turn started.</param>
    /// <param name="cancellationToken">Stops the hub.</param>
    /// <returns><c>null</c>, or the problem when the connection to the line failed.</returns>
    private async Task<string?> TakeTurnAsync(
        PolledMeter meter,
        IReadOnlyList<RegisterBlock> blocks,
        long? slowRound,
        long attemptStarted,
        CancellationToken cancellationToken)
    {
        var turn = new Turn();
        MeterIdentity? identity = null;

        foreach (var block in blocks)
        {
            if (turn.Ended)
            {
                // Not asked for: what this block holds is not known this round.
                meter.SetUnknown(block);
                continue;
            }

            await ReadBlockAsync(meter, block, turn, cancellationToken).ConfigureAwait(false);

            // The identification is read as soon as the meter has shown that it is there, and
            // before its reading is stored: the outputs see who a meter is no later than its
            // first values. Not before the first block: a meter that is absent must cost one
            // timeout, and that block is the one that is needed every round anyway.
            if (meter.NeedsIdentification && identity is null && turn.Answered && !turn.Ended)
            {
                identity = await IdentifyAsync(meter, turn, cancellationToken).ConfigureAwait(false);
            }
        }

        if (turn.Answered)
        {
            if (slowRound is { } round)
            {
                // Also when a slow block failed: it is tried again at the slow interval, not
                // every round, so that a block a meter keeps refusing costs no more than that.
                meter.LastSlowRound = round;
                meter.ReadEverything = false;
            }

            // What is wrong with the meter is what is wrong with any of its blocks, also one
            // that was not read this round: its values are still unknown in this reading.
            RecordAnswer(meter, identity, meter.FirstBlockProblem());
        }
        else
        {
            RecordNoAnswer(
                meter,
                turn.Problem ?? "no answer",
                turn.ConnectionProblem is null ? attemptStarted : null);
        }

        return turn.ConnectionProblem;
    }

    private async Task ReadBlockAsync(PolledMeter meter, RegisterBlock block, Turn turn, CancellationToken cancellationToken)
    {
        var result = await _client.ReadAsync(meter.Info.UnitId, block, cancellationToken).ConfigureAwait(false);

        switch (result.Status)
        {
            case BlockReadStatus.Success:
                foreach (var (quantity, value) in meter.Driver.Decode(block, result.Data.Span))
                {
                    meter.Values[quantity] = value;
                }

                turn.Answered = true;
                meter.BlockProblems.Remove(block.Name);
                BlockIsReadAgain(meter, block);
                break;

            case BlockReadStatus.DeviceException:
                // An answer: the meter is there and refuses this block. The others are still read.
                meter.SetUnknown(block);
                turn.Answered = true;
                meter.BlockProblems[block.Name] = $"{result.Problem} on block {block.Name}";
                BlockIsRefused(meter, block, result);
                break;

            case BlockReadStatus.NoAnswer:
                // The first block without an answer ends the turn: a meter that is silent must
                // cost one timeout, not one per block.
                meter.SetUnknown(block);
                turn.Problem ??= result.Problem;
                if (turn.Answered)
                {
                    meter.BlockProblems[block.Name] = $"{result.Problem} on block {block.Name}";
                }

                turn.Ended = true;
                break;

            case BlockReadStatus.ConnectionFailed:
                meter.SetUnknown(block);
                meter.BlockProblems[block.Name] = result.Problem ?? "connection failed";
                turn.Problem ??= result.Problem;
                turn.ConnectionProblem = result.Problem ?? "connection failed";
                turn.Ended = true;
                break;

            default:
                throw new InvalidOperationException($"Unknown read status {result.Status}.");
        }
    }

    /// <summary>
    /// Reads the meter's identification, once per appearance. Whatever cannot be read stays
    /// unknown: a meter works without an identity, and the read is not repeated every round
    /// (a meter that ignores it would cost a timeout each time).
    /// </summary>
    private async Task<MeterIdentity> IdentifyAsync(PolledMeter meter, Turn turn, CancellationToken cancellationToken)
    {
        meter.NeedsIdentification = false;

        var blocks = new Dictionary<RegisterBlock, ReadOnlyMemory<byte>>();
        foreach (var block in meter.Driver.IdentificationBlocks)
        {
            var result = await _client.ReadAsync(meter.Info.UnitId, block, cancellationToken).ConfigureAwait(false);

            if (result.Status == BlockReadStatus.Success)
            {
                blocks[block] = result.Data;
            }
            else if (result.Status == BlockReadStatus.ConnectionFailed)
            {
                turn.Problem ??= result.Problem;
                turn.ConnectionProblem = result.Problem ?? "connection failed";
                turn.Ended = true;
                meter.NeedsIdentification = true; // not this meter's doing: ask again next time
                break;
            }
            else if (result.Status == BlockReadStatus.NoAnswer)
            {
                // The meter answers its measurements but not this: no point in waiting for the rest.
                _logger.LogDebug(
                    "{Meter} (line {Line}): no answer to the identification ({Block})", meter.Info.Key, _line.Name, block.Name);
                break;
            }
            else
            {
                _logger.LogDebug(
                    "{Meter} (line {Line}): identification block {Block}: {Problem}",
                    meter.Info.Key, _line.Name, block.Name, result.Problem);
            }
        }

        var identity = meter.Driver.DecodeIdentity(blocks);
        CheckModelCode(meter, identity);
        return identity;
    }

    private void CheckModelCode(PolledMeter meter, MeterIdentity identity)
    {
        var expected = meter.Driver.ExpectedModelCode;
        if (expected is null || identity.ModelCode is null
            || string.Equals(expected, identity.ModelCode, StringComparison.OrdinalIgnoreCase))
        {
            meter.WarnedModelCode = null;
            return;
        }

        // Once per meter and code, not every time the meter comes back.
        if (meter.WarnedModelCode != identity.ModelCode)
        {
            meter.WarnedModelCode = identity.ModelCode;
            _logger.LogWarning(
                "{Meter} (line {Line}, unit id {UnitId}) reports model code {Actual}, but a {Type} reports {Expected}. " +
                "Is the right Type configured for this device? It is still read as configured",
                meter.Info.Key, _line.Name, meter.Info.UnitId, identity.ModelCode, meter.Info.Type, expected);
        }
    }

    /// <summary>A turn in which the meter answered at least one block.</summary>
    private void RecordAnswer(PolledMeter meter, MeterIdentity? identity, string? problem)
    {
        var first = !meter.EverAnswered;
        var cameBack = meter.Unavailable;

        meter.EverAnswered = true;
        meter.SilentRounds = 0;
        meter.Unavailable = false;
        meter.LastSilentAttempt = null;

        var now = _time.GetUtcNow();
        var reading = new MeterReading(meter.Info.Key, now, meter.Values);
        var state = _board.Update(meter.Info.Key, state => state with
        {
            Identity = identity ?? state.Identity,
            Reading = reading,
            Available = true,
            LastAnswered = now,
            Problem = problem,
        });

        if (first)
        {
            _logger.LogInformation(
                "{Meter} (line {Line}, unit id {UnitId}) answers: {Manufacturer} {Model}, serial number {SerialNumber}, firmware {Firmware}",
                meter.Info.Key, _line.Name, meter.Info.UnitId, meter.Info.Manufacturer, meter.Info.Model,
                state.Identity.SerialNumber ?? "unknown", state.Identity.FirmwareVersion ?? "unknown");
        }
        else if (cameBack && meter.UnavailableLogged)
        {
            _logger.LogInformation(
                "{Meter} (line {Line}, unit id {UnitId}) answers again", meter.Info.Key, _line.Name, meter.Info.UnitId);
        }

        meter.UnavailableLogged = false;
    }

    /// <summary>
    /// A round in which the meter did not answer at all. Its last reading stays on the board.
    /// </summary>
    /// <param name="meter">The meter.</param>
    /// <param name="problem">Why.</param>
    /// <param name="attemptStarted">
    /// When the meter was asked; <c>null</c> when it was not the meter that failed but the line.
    /// </param>
    private void RecordNoAnswer(PolledMeter meter, string problem, long? attemptStarted)
    {
        // A round that is missed now and then changes nothing: no reading is stored for it, and
        // the slow values are still good for the next one.
        meter.SilentRounds++;
        if (meter.SilentRounds >= RoundsUntilUnavailable && !meter.Unavailable)
        {
            meter.Unavailable = true;

            // When it is back it may be another meter, and nothing that was read before the
            // gap is current: everything is unknown until it was read again, in one full turn.
            meter.NeedsIdentification = meter.Driver.IdentificationBlocks.Count > 0;
            meter.ReadEverything = true;
            meter.BlockProblems.Clear();
            foreach (var block in meter.Driver.Blocks)
            {
                meter.SetUnknown(block);
            }
        }

        // After a line failure the meter is asked as soon as the line is back, whatever its own
        // retry interval says.
        meter.LastSilentAttempt = attemptStarted;

        if (meter.Unavailable && !meter.UnavailableLogged && attemptStarted is not null)
        {
            // Not while the line is down: then the line's own warning says it for all its meters.
            meter.UnavailableLogged = true;
            _logger.LogWarning(
                "{Meter} (line {Line}, unit id {UnitId}) does not answer ({Problem}). It is unavailable and is tried again every {Retry} s",
                meter.Info.Key, _line.Name, meter.Info.UnitId, problem, Seconds(_offlineRetryInterval));
        }

        var unavailable = meter.Unavailable;
        _board.Update(meter.Info.Key, state => state with
        {
            Available = state.Available && !unavailable,
            Problem = problem,
        });
    }

    private void BlockIsRefused(PolledMeter meter, RegisterBlock block, BlockReadResult result)
    {
        // Once per meter and block until it goes away, not once per round.
        if (meter.RefusedBlocks.Add(block.Name))
        {
            _logger.LogWarning(
                "{Meter} (line {Line}, unit id {UnitId}): block {Block} is answered with {Problem}. Its values are unknown; the meter's other values are still read",
                meter.Info.Key, _line.Name, meter.Info.UnitId, block, result.Problem);
        }
    }

    private void BlockIsReadAgain(PolledMeter meter, RegisterBlock block)
    {
        if (meter.RefusedBlocks.Remove(block.Name))
        {
            _logger.LogInformation(
                "{Meter} (line {Line}): block {Block} is read again", meter.Info.Key, _line.Name, block.Name);
        }
    }

    private void CompleteRound(TimeSpan duration, string? lineProblem, bool reached)
    {
        if (lineProblem is not null)
        {
            _roundsDown++;
            if (_connected != false)
            {
                // By transition: one line when it goes down, not one per failed round.
                _connected = false;
                _logger.LogWarning(
                    "Line {Line}: no connection to {Endpoint} ({Problem}). The hub keeps trying",
                    _line.Name, _line.Endpoint, lineProblem);
            }
        }
        else if (reached)
        {
            _roundsDown = 0;
            if (_connected != true)
            {
                _connected = true;
                _logger.LogInformation("Line {Line}: connected to {Endpoint}", _line.Name, _line.Endpoint);
            }
        }

        _board.UpdateLine(_line.Name, state => state with
        {
            Connected = _connected == true,
            LastRoundDuration = duration,
            Problem = _connected == false ? lineProblem ?? state.Problem : null,
        });

        // Every round on a working line counts, also one in which no meter was due: otherwise
        // the rare rounds that wait for an unavailable meter would be all the monitor sees.
        if (lineProblem is null)
        {
            ReportOverruns(duration);
        }
    }

    private void ReportOverruns(TimeSpan duration)
    {
        switch (_overruns.Record(_time.GetUtcNow(), duration))
        {
            case OverrunVerdict.KeepsOverrunning:
                _logger.LogWarning(
                    "Line {Line}: a round over its {Count} device(s) takes about {Duration} s, longer than the poll interval of {Interval} s. " +
                    "Values update slower than configured. Raise the baud rate of the line (meters and gateway), or set a longer PollInterval",
                    _line.Name, _meters.Length, Seconds(_overruns.TypicalDuration), Seconds(_line.PollInterval));
                break;

            case OverrunVerdict.FitsAgain:
                _logger.LogInformation(
                    "Line {Line}: rounds fit the poll interval of {Interval} s again",
                    _line.Name, Seconds(_line.PollInterval));
                break;
        }
    }

    private static string Seconds(TimeSpan duration)
        => duration.TotalSeconds.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>What happened so far in one meter's turn.</summary>
    private sealed class Turn
    {
        /// <summary>The meter answered at least one request, with registers or with an exception.</summary>
        public bool Answered { get; set; }

        /// <summary>No further request is sent to the meter this round.</summary>
        public bool Ended { get; set; }

        public string? Problem { get; set; }

        /// <summary>Set when the connection to the line failed.</summary>
        public string? ConnectionProblem { get; set; }
    }

    /// <summary>What the loop remembers about a meter between rounds.</summary>
    private sealed class PolledMeter(MeterLayout layout)
    {
        public MeterInfo Info { get; } = layout.Info;

        public IMeterDriver Driver { get; } = layout.Driver;

        /// <summary>The current value of every quantity the meter offers; <c>null</c> for unknown.</summary>
        public Dictionary<MeterQuantity, double?> Values { get; } =
            layout.Info.Quantities.ToDictionary(quantity => quantity, _ => (double?)null);

        /// <summary>The blocks the meter currently answers with an exception, by name.</summary>
        public HashSet<string> RefusedBlocks { get; } = [];

        public string? LoggedError { get; set; }

        public bool EverAnswered { get; set; }

        /// <summary>How many rounds in a row the meter did not answer.</summary>
        public int SilentRounds { get; set; }

        /// <summary>Silent for <see cref="RoundsUntilUnavailable"/> rounds or more.</summary>
        public bool Unavailable { get; set; }

        /// <summary>Whether the user was told that the meter is unavailable.</summary>
        public bool UnavailableLogged { get; set; }

        /// <summary>
        /// When the meter was last asked without answering; <c>null</c> when it answered, or
        /// when it was the line that failed.
        /// </summary>
        public long? LastSilentAttempt { get; set; }

        /// <summary>The identification is to be read in the meter's next answered turn.</summary>
        public bool NeedsIdentification { get; set; } = layout.Driver.IdentificationBlocks.Count > 0;

        /// <summary>The unexpected model code the user was told about.</summary>
        public string? WarnedModelCode { get; set; }

        /// <summary>
        /// The meter's next turn reads the slow blocks too: it was never read, or it was away.
        /// </summary>
        public bool ReadEverything { get; set; } = true;

        /// <summary>The start of the round in which the slow blocks were last read.</summary>
        public long? LastSlowRound { get; set; }

        /// <summary>What is wrong with a block, by block name, until the block is read again.</summary>
        public Dictionary<string, string> BlockProblems { get; } = [];

        private readonly IReadOnlyList<RegisterBlock> _fastBlocks =
            [.. layout.Driver.Blocks.Where(block => block.Cadence == BlockCadence.Fast)];

        /// <summary>The blocks of a turn: all of them, or the fast ones only.</summary>
        public IReadOnlyList<RegisterBlock> BlocksFor(bool readSlow) => readSlow ? Driver.Blocks : _fastBlocks;

        /// <summary>The problem of the first block, in the driver's order, that has one.</summary>
        public string? FirstBlockProblem()
        {
            if (BlockProblems.Count == 0)
            {
                return null;
            }

            foreach (var block in Driver.Blocks)
            {
                if (BlockProblems.TryGetValue(block.Name, out var problem))
                {
                    return problem;
                }
            }

            return null;
        }

        public void SetUnknown(RegisterBlock block)
        {
            foreach (var quantity in Driver.QuantitiesIn(block))
            {
                Values[quantity] = null;
            }
        }
    }
}
