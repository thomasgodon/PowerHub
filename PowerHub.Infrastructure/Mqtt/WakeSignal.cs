namespace PowerHub.Infrastructure.Mqtt;

/// <summary>
/// A coalescing wake-up for the MQTT background loop: any number of <see cref="Set"/> calls
/// before the next wait wake it once. Setting never blocks and never builds a queue, which is
/// what lets a poll loop leave a note and return at once.
/// </summary>
internal sealed class WakeSignal
{
    private TaskCompletionSource _source = NewSource();

    public void Set() => Volatile.Read(ref _source).TrySetResult();

    /// <summary>Waits until <see cref="Set"/> is called or the timeout elapses, whichever comes first.</summary>
    public async Task WaitAsync(TimeSpan timeout, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        var source = Volatile.Read(ref _source);

        try
        {
            await source.Task.WaitAsync(timeout, timeProvider, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return;
        }

        // Consumed: arm a fresh source. A Set that lands in between is not lost in any way that
        // matters, because the caller runs a full cycle right after this returns.
        Interlocked.CompareExchange(ref _source, NewSource(), source);
    }

    private static TaskCompletionSource NewSource() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
