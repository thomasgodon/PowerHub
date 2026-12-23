using System.Net.Sockets;
using FluentModbus;
using Microsoft.Extensions.Logging;
using PowerHub.Application.Lines;
using PowerHub.Application.Meters;
using PowerHub.Application.Options;

namespace PowerHub.Infrastructure.Modbus;

/// <summary>
/// A line reached over Modbus TCP: decides what a failure means and when the connection is
/// replaced.
/// <para>
/// <b>The connection is thrown away after anything but a clean answer</b> (the registers, or an
/// exception response) and a new one is opened for the next request. Two reasons. A response
/// carries the transaction number and unit id of its request, but the library does not compare
/// them: on a connection where a request timed out, the late answer of that request would be
/// taken for the answer to the next one, and one meter's values would be published as another's.
/// And a connection that has failed is not reliably reported as closed, so re-using the object
/// would fail on the dead socket for ever.
/// </para>
/// </summary>
internal sealed class ModbusTcpLineClient : ILineClient
{
    /// <summary>How long opening a connection may take. A gateway on a local network answers in milliseconds.</summary>
    internal static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);

    private const int GatewayPathUnavailable = 10;
    private const int GatewayTargetDeviceFailedToRespond = 11;

    private readonly IModbusConnector _connector;
    private readonly ILogger _logger;
    private readonly string _name;
    private readonly string _host;
    private readonly int _port;
    private readonly TimeSpan _responseTimeout;
    private IModbusConnection? _connection;

    public ModbusTcpLineClient(LineOptions line, IModbusConnector connector, ILogger<ModbusTcpLineClient> logger)
    {
        _connector = connector;
        _logger = logger;
        _name = line.Name;
        _host = line.Host.Trim();
        _port = line.Port;
        _responseTimeout = line.ResponseTimeout;
    }

    public async Task<BlockReadResult> ReadAsync(byte unitId, RegisterBlock block, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_connection is null)
        {
            try
            {
                _connection = await _connector
                    .ConnectAsync(_host, _port, ConnectTimeout, _responseTimeout, cancellationToken)
                    .ConfigureAwait(false);
                _logger.LogDebug("Line {Line}: connected to {Host}:{Port}", _name, _host, _port);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                _logger.LogDebug(e, "Line {Line}: could not connect to {Host}:{Port}", _name, _host, _port);
                return BlockReadResult.ConnectionFailed(DescribeTransportFailure(e, connecting: true));
            }
        }

        try
        {
            var data = await _connection
                .ReadAsync(unitId, block.Table, block.Start, block.Count, cancellationToken)
                .ConfigureAwait(false);

            if (data.Length != block.ByteCount)
            {
                // Not the answer to this request: the connection is out of step.
                DropConnection();
                return BlockReadResult.NoAnswer(
                    $"invalid response ({data.Length} bytes instead of {block.ByteCount})");
            }

            return BlockReadResult.Success(data);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            DropConnection();
            throw;
        }
        catch (TimeoutException)
        {
            DropConnection();
            return BlockReadResult.NoAnswer();
        }
        catch (ModbusException e)
        {
            var code = (int)e.ExceptionCode;
            switch (code)
            {
                case GatewayPathUnavailable or GatewayTargetDeviceFailedToRespond:
                    // The gateway answered in the device's place: the device did not. The
                    // connection itself is in order.
                    return BlockReadResult.NoAnswer($"no answer (gateway exception {code})");

                case >= 1 and <= 8:
                    return BlockReadResult.DeviceException(code);

                default:
                    // The library's own complaint about a frame (wrong protocol id, function
                    // code or length): what arrived is not the answer to this request.
                    DropConnection();
                    return BlockReadResult.NoAnswer("invalid response");
            }
        }
        catch (Exception e) when (IsTransportFailure(e))
        {
            _logger.LogDebug(e, "Line {Line}: the connection failed", _name);
            DropConnection();
            return BlockReadResult.ConnectionFailed(DescribeTransportFailure(e, connecting: false));
        }
        catch
        {
            // Not something a line does. The caller hears about it; the connection is not trusted.
            DropConnection();
            throw;
        }
    }

    /// <summary>
    /// What a broken connection looks like: the socket's own errors, and the library's
    /// <see cref="InvalidOperationException"/> for "closed unexpectedly".
    /// </summary>
    private static bool IsTransportFailure(Exception exception)
        => exception is IOException or SocketException or ObjectDisposedException or InvalidOperationException;

    internal static string DescribeTransportFailure(Exception exception, bool connecting)
    {
        var socketException = exception as SocketException ?? exception.InnerException as SocketException;

        return (exception, socketException?.SocketErrorCode) switch
        {
            (TimeoutException, _) => "connection timed out",
            (_, SocketError.TimedOut) => "connection timed out",
            (_, SocketError.ConnectionRefused) => "connection refused",
            (_, SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain) => "host name not found",
            (_, SocketError.HostUnreachable or SocketError.NetworkUnreachable or SocketError.HostDown
                or SocketError.NetworkDown) => "host unreachable",
            (_, SocketError.ConnectionReset or SocketError.ConnectionAborted or SocketError.Shutdown) => "connection reset",
            (_, { } error) => $"socket error {error}",
            _ => connecting ? "connection failed" : "connection closed",
        };
    }

    private void DropConnection()
    {
        _connection?.Dispose();
        _connection = null;
    }

    public ValueTask DisposeAsync()
    {
        DropConnection();
        return ValueTask.CompletedTask;
    }
}

internal sealed class ModbusTcpLineClientFactory(IModbusConnector connector, ILoggerFactory loggerFactory)
    : ILineClientFactory
{
    public ILineClient Create(LineOptions line)
        => new ModbusTcpLineClient(line, connector, loggerFactory.CreateLogger<ModbusTcpLineClient>());
}
