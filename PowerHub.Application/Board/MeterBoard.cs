using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;
using PowerHub.Domain;

namespace PowerHub.Application.Board;

/// <summary>
/// The board. The poll loops are its only writers (<see cref="Update"/>, <see cref="UpdateLine"/>);
/// everything else reads.
/// </summary>
internal sealed class MeterBoard : IMeterBoard
{
    private readonly Lock _gate = new();
    private readonly Dictionary<MeterKey, MeterState> _meters = [];
    private readonly Dictionary<string, LineState> _lines = new(StringComparer.OrdinalIgnoreCase);
    private readonly MeterKey[] _meterOrder;
    private readonly string[] _lineOrder;
    private readonly ConcurrentDictionary<IMeterBoardObserver, bool> _failing = new();
    private readonly ILogger<MeterBoard> _logger;
    private IMeterBoardObserver[] _observers = [];

    public MeterBoard(HubLayout layout, ILogger<MeterBoard> logger)
    {
        _logger = logger;

        foreach (var line in layout.Lines)
        {
            _lines.Add(line.Info.Name, new LineState(line.Info));
            foreach (var meter in line.Meters)
            {
                _meters.Add(meter.Info.Key, new MeterState(meter.Info));
            }
        }

        _lineOrder = [.. layout.Lines.Select(line => line.Info.Name)];
        _meterOrder = [.. layout.Lines.SelectMany(line => line.Meters).Select(meter => meter.Info.Key)];
    }

    public IReadOnlyList<LineState> Lines
    {
        get
        {
            lock (_gate)
            {
                return [.. _lineOrder.Select(name => _lines[name])];
            }
        }
    }

    public IReadOnlyList<MeterState> Meters
    {
        get
        {
            lock (_gate)
            {
                return [.. _meterOrder.Select(key => _meters[key])];
            }
        }
    }

    public bool TryGetMeter(MeterKey key, [NotNullWhen(true)] out MeterState? state)
    {
        lock (_gate)
        {
            return _meters.TryGetValue(key, out state);
        }
    }

    public void Subscribe(IMeterBoardObserver observer)
    {
        ArgumentNullException.ThrowIfNull(observer);

        lock (_gate)
        {
            if (!_observers.Contains(observer))
            {
                _observers = [.. _observers, observer];
            }
        }
    }

    /// <summary>
    /// Changes a meter's state and tells the observers, unless the change changed nothing.
    /// </summary>
    public MeterState Update(MeterKey key, Func<MeterState, MeterState> change)
    {
        MeterState updated;
        IMeterBoardObserver[] observers;

        lock (_gate)
        {
            var current = _meters[key];
            updated = change(current);
            if (updated == current)
            {
                return current;
            }

            _meters[key] = updated;
            observers = _observers;
        }

        // Outside the lock: an observer may read the board.
        foreach (var observer in observers)
        {
            Notify(observer, () => observer.MeterChanged(updated));
        }

        return updated;
    }

    /// <summary>Changes a line's state and tells the observers, unless the change changed nothing.</summary>
    public LineState UpdateLine(string name, Func<LineState, LineState> change)
    {
        LineState updated;
        IMeterBoardObserver[] observers;

        lock (_gate)
        {
            var current = _lines[name];
            updated = change(current);
            if (updated == current)
            {
                return current;
            }

            _lines[name] = updated;
            observers = _observers;
        }

        foreach (var observer in observers)
        {
            Notify(observer, () => observer.LineChanged(updated));
        }

        return updated;
    }

    /// <summary>
    /// Calls one observer. Its exception stays here: one output's trouble must not stop a poll
    /// or keep another output from hearing about the change. Logged once per observer until it
    /// works again, not once per change.
    /// </summary>
    private void Notify(IMeterBoardObserver observer, Action call)
    {
        try
        {
            call();
            _failing.TryRemove(observer, out _);
        }
        catch (Exception e)
        {
            if (_failing.TryAdd(observer, true))
            {
                _logger.LogError(
                    e,
                    "{Observer} failed while handling a change on the meter board; it will be called again on the next change",
                    observer.GetType().Name);
            }
        }
    }
}
