using System.Globalization;
using Microsoft.Extensions.Logging;
using PowerHub.Application.Board;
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
/// </summary>
internal sealed class LinePoller
{
    private static readonly TimeSpan FirstBackOff = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LongestBackOff = TimeSpan.FromSeconds(30);

    private readonly LineInfo _line;
    private readonly ILineClient _client;
    private readonly MeterBoard _board;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly PolledMeter[] _meters;
    private readonly OverrunMonitor _overruns;

    /// <summary><c>null</c> until the first attempt; then whether the connection worked in the last round that used it.</summary>
    private bool? _connected;

    /// <summary>How many rounds in a row found the line down.</summary>
    private int _roundsDown;

    private string? _loggedRoundError;

    public LinePoller(LineLayout line, ILineClient client, MeterBoard board, TimeProvider time, ILogger logger)
    {
        _line = line.Info;
        _client = client;
        _board = board;
        _time = time;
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

        foreach (var meter in _meters)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (lineProblem is not null)
            {
                // The line is down: this meter fails too, without waiting for a timeout of its own.
                RecordNoAnswer(meter, lineProblem);
                continue;
            }

            try
            {
                var connectionProblem = await TakeTurnAsync(meter, cancellationToken).ConfigureAwait(false);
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

                RecordNoAnswer(meter, $"error: {e.Message}");
            }
        }

        CompleteRound(_time.GetElapsedTime(started), lineProblem, reached);
    }

    /// <summary>
    /// Reads one meter's blocks and stores the result.
    /// </summary>
    /// <returns><c>null</c>, or the problem when the connection to the line failed.</returns>
    private async Task<string?> TakeTurnAsync(PolledMeter meter, CancellationToken cancellationToken)
    {
        var answered = false;
        var turnEnded = false;
        string? problem = null;
        string? connectionProblem = null;

        foreach (var block in meter.Driver.Blocks)
        {
            if (turnEnded)
            {
                // Not asked for: what this block holds is not known this round.
                meter.SetUnknown(block);
                continue;
            }

            var result = await _client.ReadAsync(meter.Info.UnitId, block, cancellationToken).ConfigureAwait(false);

            switch (result.Status)
            {
                case BlockReadStatus.Success:
                    foreach (var (quantity, value) in meter.Driver.Decode(block, result.Data.Span))
                    {
                        meter.Values[quantity] = value;
                    }

                    answered = true;
                    BlockIsReadAgain(meter, block);
                    break;

                case BlockReadStatus.DeviceException:
                    // An answer: the meter is there and refuses this block. The others are still read.
                    meter.SetUnknown(block);
                    answered = true;
                    problem ??= $"{result.Problem} on block {block.Name}";
                    BlockIsRefused(meter, block, result);
                    break;

                case BlockReadStatus.NoAnswer:
                    // The first block without an answer ends the turn: a meter that is silent
                    // must cost one timeout, not one per block.
                    meter.SetUnknown(block);
                    problem ??= answered ? $"{result.Problem} on block {block.Name}" : result.Problem;
                    turnEnded = true;
                    break;

                case BlockReadStatus.ConnectionFailed:
                    meter.SetUnknown(block);
                    problem ??= result.Problem;
                    connectionProblem = result.Problem ?? "connection failed";
                    turnEnded = true;
                    break;

                default:
                    throw new InvalidOperationException($"Unknown read status {result.Status}.");
            }
        }

        if (answered)
        {
            var now = _time.GetUtcNow();
            var reading = new MeterReading(meter.Info.Key, now, meter.Values);
            _board.Update(meter.Info.Key, state => state with
            {
                Reading = reading,
                Available = true,
                LastAnswered = now,
                Problem = problem,
            });
        }
        else
        {
            RecordNoAnswer(meter, problem ?? "no answer");
        }

        return connectionProblem;
    }

    /// <summary>A round in which the meter did not answer at all. Its last reading stays on the board.</summary>
    private void RecordNoAnswer(PolledMeter meter, string problem)
    {
        foreach (var block in meter.Driver.Blocks)
        {
            meter.SetUnknown(block);
        }

        _board.Update(meter.Info.Key, state => state with { Available = false, Problem = problem });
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

        if (lineProblem is null && reached)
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

        public void SetUnknown(RegisterBlock block)
        {
            foreach (var quantity in Driver.QuantitiesIn(block))
            {
                Values[quantity] = null;
            }
        }
    }
}
