using System.Net.Sockets;
using FluentModbus;
using PowerHub.Application.Meters;

namespace PowerHub.Infrastructure.Modbus;

/// <summary>
/// Opens Modbus TCP connections with FluentModbus. With <see cref="FluentModbusConnection"/> the
/// only code that touches the library.
/// </summary>
internal sealed class FluentModbusConnector : IModbusConnector
{
    public async Task<IModbusConnection> ConnectAsync(
        string host, int port, TimeSpan connectTimeout, TimeSpan responseTimeout, CancellationToken cancellationToken)
    {
        // The socket is opened here rather than by the library: its own Connect blocks a thread,
        // takes no host name and cannot be cancelled.
        var tcpClient = new TcpClient { NoDelay = true };
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(connectTimeout);
            try
            {
                await tcpClient.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("The connection was not opened in time.");
            }

            // The library waits for an answer for as long as the stream's read timeout says.
            // For a socket it did not open itself it leaves that timeout alone, so it is set here.
            var stream = tcpClient.GetStream();
            var milliseconds = (int)Math.Clamp(responseTimeout.TotalMilliseconds, 1, int.MaxValue);
            stream.ReadTimeout = milliseconds;
            stream.WriteTimeout = milliseconds;

            var modbusClient = new ModbusTcpClient();
            modbusClient.Initialize(tcpClient, ModbusEndianness.BigEndian);

            return new FluentModbusConnection(tcpClient, modbusClient);
        }
        catch
        {
            tcpClient.Dispose();
            throw;
        }
    }
}

internal sealed class FluentModbusConnection(TcpClient tcpClient, ModbusTcpClient modbusClient) : IModbusConnection
{
    public async Task<ReadOnlyMemory<byte>> ReadAsync(
        byte unitId, RegisterTable table, ushort start, ushort count, CancellationToken cancellationToken)
    {
        // The low-level calls return the registers as they came off the wire. The memory is the
        // library's own frame buffer, reused by the next request: copy it.
        var data = table switch
        {
            RegisterTable.Input => await modbusClient
                .ReadInputRegistersAsync(unitId, start, count, cancellationToken).ConfigureAwait(false),
            RegisterTable.Holding => await modbusClient
                .ReadHoldingRegistersAsync(unitId, start, count, cancellationToken).ConfigureAwait(false),
            _ => throw new ArgumentOutOfRangeException(nameof(table), table, "Not a register table."),
        };

        return data.ToArray();
    }

    public void Dispose()
    {
        // Either may already be closed (the library closes the stream itself when a read times
        // out); neither failure matters to anyone.
        try
        {
            modbusClient.Dispose();
        }
        catch (Exception)
        {
            // Nothing to do.
        }

        try
        {
            tcpClient.Dispose();
        }
        catch (Exception)
        {
            // Nothing to do.
        }
    }
}
