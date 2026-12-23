using PowerHub.Application.Meters;
using PowerHub.Application.Options;

namespace PowerHub.Application.Lines;

/// <summary>
/// The connection to one line: read a block of registers from a device on it.
/// <para>
/// A line is one bus, so there is one request at a time: a client is used by one caller, the
/// line's poll loop, and is not safe for concurrent use. It connects when it is first asked to
/// read and again after the connection was lost; the caller decides how long to wait between
/// attempts.
/// </para>
/// </summary>
public interface ILineClient : IAsyncDisposable
{
    /// <summary>
    /// Reads one block from the device with a unit id. Failures that belong to a line in normal
    /// use (no answer, an exception response, no connection) are returned, not thrown.
    /// </summary>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    Task<BlockReadResult> ReadAsync(byte unitId, RegisterBlock block, CancellationToken cancellationToken);
}

/// <summary>Creates the client for a configured line.</summary>
public interface ILineClientFactory
{
    ILineClient Create(LineOptions line);
}
