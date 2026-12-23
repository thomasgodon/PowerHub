using PowerHub.Application.Meters;

namespace PowerHub.Infrastructure.Modbus;

/// <summary>
/// One open Modbus TCP connection. The seam between <see cref="ModbusTcpLineClient"/>, which
/// decides what a failure means and when to reconnect, and the library that puts frames on a
/// socket. An implementation throws what the library and the socket throw.
/// </summary>
internal interface IModbusConnection : IDisposable
{
    /// <summary>Reads registers and returns them in wire order, two bytes each, in a buffer of the caller's own.</summary>
    Task<ReadOnlyMemory<byte>> ReadAsync(
        byte unitId, RegisterTable table, ushort start, ushort count, CancellationToken cancellationToken);
}

/// <summary>Opens connections.</summary>
internal interface IModbusConnector
{
    /// <exception cref="TimeoutException">The connection was not open within <paramref name="connectTimeout"/>.</exception>
    Task<IModbusConnection> ConnectAsync(
        string host, int port, TimeSpan connectTimeout, TimeSpan responseTimeout, CancellationToken cancellationToken);
}
