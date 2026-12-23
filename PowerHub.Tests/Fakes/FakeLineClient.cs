using Microsoft.Extensions.Time.Testing;
using PowerHub.Application.Lines;
using PowerHub.Application.Meters;

namespace PowerHub.Tests.Fakes;

/// <summary>
/// A line for tests: every unit id behaves as the test says, every request is recorded, and
/// time passes on the test's clock (an answer takes <see cref="AnswerTime"/>, no answer takes
/// <see cref="Timeout"/>) instead of on a real one.
/// </summary>
internal sealed class FakeLineClient(FakeTimeProvider time) : ILineClient
{
    private readonly Lock _gate = new();
    private readonly List<Request> _requests = [];
    private readonly Dictionary<byte, Func<RegisterBlock, BlockReadResult>> _units = [];
    private int _inFlight;

    public sealed record Request(byte UnitId, RegisterBlock Block, DateTimeOffset At)
    {
        public override string ToString() => $"{UnitId}:{Block.Name}";
    }

    /// <summary>How long a meter takes to answer.</summary>
    public TimeSpan AnswerTime { get; set; } = TimeSpan.FromMilliseconds(50);

    /// <summary>How long the line waits for a meter that does not answer.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>When set, the connection cannot be opened and every read fails with this problem.</summary>
    public string? Down { get; set; }

    /// <summary>How long a failed attempt to connect takes.</summary>
    public TimeSpan ConnectTime { get; set; } = TimeSpan.Zero;

    /// <summary>When set, awaited by every read before it answers: lets a test keep a request in flight.</summary>
    public Func<CancellationToken, Task>? Hold { get; set; }

    /// <summary>Whether two requests were ever in flight at once. A line allows one.</summary>
    public bool Overlapped { get; private set; }

    public bool Disposed { get; private set; }

    public IReadOnlyList<Request> Requests
    {
        get
        {
            lock (_gate)
            {
                return [.. _requests];
            }
        }
    }

    /// <summary>The requests so far as text, <c>unit:block</c>, for compact assertions.</summary>
    public string[] Trace => [.. Requests.Select(request => request.ToString())];

    public void ClearRequests()
    {
        lock (_gate)
        {
            _requests.Clear();
        }
    }

    /// <summary>Says how a unit id answers. A unit id nobody mentioned answers every block with zeros.</summary>
    public void Unit(byte unitId, Func<RegisterBlock, BlockReadResult> behaviour) => _units[unitId] = behaviour;

    public void Silent(byte unitId) => Unit(unitId, _ => BlockReadResult.NoAnswer());

    public void Answering(byte unitId) => _units.Remove(unitId);

    public static BlockReadResult Zeros(RegisterBlock block) => BlockReadResult.Success(new byte[block.ByteCount]);

    public async Task<BlockReadResult> ReadAsync(byte unitId, RegisterBlock block, CancellationToken cancellationToken)
    {
        if (Interlocked.Increment(ref _inFlight) != 1)
        {
            Overlapped = true;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            lock (_gate)
            {
                _requests.Add(new Request(unitId, block, time.GetUtcNow()));
            }

            if (Hold is { } hold)
            {
                await hold(cancellationToken);
            }

            if (Down is { } problem)
            {
                time.Advance(ConnectTime);
                return BlockReadResult.ConnectionFailed(problem);
            }

            var result = _units.TryGetValue(unitId, out var behaviour) ? behaviour(block) : Zeros(block);
            time.Advance(result.Status == BlockReadStatus.NoAnswer ? Timeout : AnswerTime);
            return result;
        }
        finally
        {
            Interlocked.Decrement(ref _inFlight);
        }
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}

internal sealed class FakeLineClientFactory(Func<string, ILineClient> create) : ILineClientFactory
{
    public List<string> Created { get; } = [];

    public ILineClient Create(Application.Options.LineOptions line)
    {
        Created.Add(line.Name);
        return create(line.Name);
    }
}
