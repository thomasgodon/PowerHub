using PowerHub.Application.Board;

namespace PowerHub.Tests.Fakes;

/// <summary>An output that only remembers what it was told.</summary>
internal sealed class RecordingObserver : IMeterBoardObserver
{
    private readonly Lock _gate = new();
    private readonly List<MeterState> _meters = [];
    private readonly List<LineState> _lines = [];

    /// <summary>Set to make every call fail, as a defective output would.</summary>
    public Exception? Failure { get; set; }

    public IReadOnlyList<MeterState> MeterChanges
    {
        get
        {
            lock (_gate)
            {
                return [.. _meters];
            }
        }
    }

    public IReadOnlyList<LineState> LineChanges
    {
        get
        {
            lock (_gate)
            {
                return [.. _lines];
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _meters.Clear();
            _lines.Clear();
        }
    }

    public void MeterChanged(MeterState state)
    {
        lock (_gate)
        {
            _meters.Add(state);
        }

        if (Failure is not null)
        {
            throw Failure;
        }
    }

    public void LineChanged(LineState state)
    {
        lock (_gate)
        {
            _lines.Add(state);
        }

        if (Failure is not null)
        {
            throw Failure;
        }
    }
}
