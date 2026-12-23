using System.Diagnostics;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using PowerHub.Application.Lines;
using PowerHub.Application.Meters;
using PowerHub.Application.Options;
using PowerHub.Infrastructure.Modbus;
using PowerHub.Tests.Fakes;

namespace PowerHub.Tests.Modbus;

/// <summary>
/// The line client with the real library, against a fake Modbus TCP server on the loopback
/// interface: what goes on the wire, what each kind of failure becomes, and that a connection
/// that failed is replaced.
/// </summary>
public class ModbusTcpLineClientTests
{
    private static readonly RegisterBlock InputBlock = new("A", RegisterTable.Input, 0x0046, 4);
    private static readonly RegisterBlock HoldingBlock = new("id", RegisterTable.Holding, 0xFC00, 2);
    private static readonly TimeSpan ResponseTimeout = TimeSpan.FromMilliseconds(300);

    private static ModbusTcpLineClient Client(int port, TimeSpan? responseTimeout = null) => new(
        new LineOptions
        {
            Name = "line1", Host = "127.0.0.1", Port = port, ResponseTimeout = responseTimeout ?? ResponseTimeout,
        },
        new FluentModbusConnector(),
        NullLogger<ModbusTcpLineClient>.Instance);

    private static CancellationToken Timeout() => new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token;

    [Fact]
    public async Task An_input_block_is_read_with_function_4_from_the_unit_id_asked_for()
    {
        await using var server = new FakeModbusServer
        {
            Handler = request => new ModbusReply.Registers(
                request.UnitId == 1 ? [0x43, 0x66, 0x33, 0x34, 1, 2, 3, 4] : [9, 8, 7, 6, 5, 4, 3, 2]),
        };
        await using var client = Client(server.Port);

        var first = await client.ReadAsync(1, InputBlock, Timeout());
        var second = await client.ReadAsync(2, InputBlock, Timeout());

        Assert.Equal(BlockReadStatus.Success, first.Status);
        Assert.Equal(new byte[] { 0x43, 0x66, 0x33, 0x34, 1, 2, 3, 4 }, first.Data.ToArray());
        Assert.Null(first.Problem);
        Assert.Equal(new byte[] { 9, 8, 7, 6, 5, 4, 3, 2 }, second.Data.ToArray());

        Assert.Equal(
            [(1, 4, 0x0046, 4), (2, 4, 0x0046, 4)],
            server.Requests.Select(r => ((int)r.UnitId, (int)r.Function, (int)r.Start, (int)r.Count)));
        Assert.Equal(1, server.Connections);
    }

    [Fact]
    public async Task A_holding_block_is_read_with_function_3()
    {
        await using var server = new FakeModbusServer
        {
            Handler = _ => new ModbusReply.Registers([0x01, 0x23, 0x45, 0x67]),
        };
        await using var client = Client(server.Port);

        var result = await client.ReadAsync(7, HoldingBlock, Timeout());

        Assert.True(result.IsSuccess);
        Assert.Equal(new byte[] { 0x01, 0x23, 0x45, 0x67 }, result.Data.ToArray());
        var request = Assert.Single(server.Requests);
        Assert.Equal((7, 3, 0xFC00, 2), (request.UnitId, request.Function, request.Start, request.Count));
    }

    [Fact]
    public async Task The_data_of_a_read_is_not_changed_by_the_next_read()
    {
        await using var server = new FakeModbusServer
        {
            Handler = request => new ModbusReply.Registers(Enumerable.Repeat(request.UnitId, 8).ToArray()),
        };
        await using var client = Client(server.Port);

        var first = await client.ReadAsync(1, InputBlock, Timeout());
        await client.ReadAsync(2, InputBlock, Timeout());

        Assert.All(first.Data.ToArray(), value => Assert.Equal(1, value));
    }

    [Fact]
    public async Task An_exception_response_is_an_answer_and_keeps_the_connection()
    {
        await using var server = new FakeModbusServer
        {
            Handler = request => request.UnitId == 1
                ? new ModbusReply.Exception(2)
                : new ModbusReply.Registers(new byte[8]),
        };
        await using var client = Client(server.Port);

        var refused = await client.ReadAsync(1, InputBlock, Timeout());
        var answered = await client.ReadAsync(2, InputBlock, Timeout());

        Assert.Equal(BlockReadStatus.DeviceException, refused.Status);
        Assert.Equal(2, refused.ExceptionCode);
        Assert.Equal("exception 2 (illegal data address)", refused.Problem);
        Assert.True(refused.Data.IsEmpty);
        Assert.True(answered.IsSuccess);
        Assert.Equal(1, server.Connections);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(11)]
    public async Task A_gateway_reporting_that_the_device_is_silent_is_no_answer(byte code)
    {
        await using var server = new FakeModbusServer { Handler = _ => new ModbusReply.Exception(code) };
        await using var client = Client(server.Port);

        var result = await client.ReadAsync(1, InputBlock, Timeout());
        await client.ReadAsync(1, InputBlock, Timeout());

        Assert.Equal(BlockReadStatus.NoAnswer, result.Status);
        Assert.Null(result.ExceptionCode);
        Assert.Equal($"no answer (gateway exception {code})", result.Problem);
        Assert.Equal(1, server.Connections); // the gateway answered properly: the connection is fine
    }

    [Fact]
    public async Task A_device_that_does_not_answer_is_no_answer_after_the_response_timeout()
    {
        await using var server = new FakeModbusServer { Handler = _ => new ModbusReply.Silence() };
        await using var client = Client(server.Port);

        var stopwatch = Stopwatch.StartNew();
        var result = await client.ReadAsync(1, InputBlock, Timeout());
        stopwatch.Stop();

        Assert.Equal(BlockReadStatus.NoAnswer, result.Status);
        Assert.Equal("no answer", result.Problem);
        Assert.InRange(stopwatch.Elapsed, ResponseTimeout - TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task After_a_timeout_the_next_request_uses_a_new_connection()
    {
        // The late answer to a request that timed out must never be taken for the answer to the
        // next request, which may be for another meter.
        await using var server = new FakeModbusServer
        {
            Handler = request => request.UnitId == 1 ? new ModbusReply.Silence() : new ModbusReply.Registers(new byte[8]),
        };
        await using var client = Client(server.Port);

        var silent = await client.ReadAsync(1, InputBlock, Timeout());
        var answered = await client.ReadAsync(2, InputBlock, Timeout());

        Assert.Equal(BlockReadStatus.NoAnswer, silent.Status);
        Assert.True(answered.IsSuccess);
        Assert.Equal([1, 2], server.Requests.Select(request => request.Connection));
    }

    [Fact]
    public async Task An_answer_of_the_wrong_length_is_not_accepted()
    {
        await using var server = new FakeModbusServer { Handler = _ => new ModbusReply.Registers(new byte[4]) };
        await using var client = Client(server.Port);

        var result = await client.ReadAsync(1, InputBlock, Timeout());
        await client.ReadAsync(1, InputBlock, Timeout());

        Assert.Equal(BlockReadStatus.NoAnswer, result.Status);
        Assert.StartsWith("invalid response", result.Problem);
        Assert.Equal(2, server.Connections);
    }

    [Fact]
    public async Task A_connection_closed_by_the_gateway_is_a_connection_failure_and_heals()
    {
        var close = true;
        await using var server = new FakeModbusServer
        {
            Handler = _ => close ? new ModbusReply.Close() : new ModbusReply.Registers(new byte[8]),
        };
        await using var client = Client(server.Port);

        var failed = await client.ReadAsync(1, InputBlock, Timeout());
        close = false;
        var healed = await client.ReadAsync(1, InputBlock, Timeout());

        Assert.Equal(BlockReadStatus.ConnectionFailed, failed.Status);
        Assert.NotNull(failed.Problem);
        Assert.True(healed.IsSuccess);
        Assert.Equal(2, server.Connections);
    }

    [Fact]
    public async Task A_gateway_that_restarts_is_reached_again_without_a_new_client()
    {
        await using var server = new FakeModbusServer();
        await using var client = Client(server.Port);

        Assert.True((await client.ReadAsync(1, InputBlock, Timeout())).IsSuccess);

        await server.Stop();
        server.Start();

        // The first request finds the old connection dead; from the next one on the line works.
        var afterRestart = await client.ReadAsync(1, InputBlock, Timeout());
        var next = await client.ReadAsync(1, InputBlock, Timeout());

        Assert.Equal(BlockReadStatus.ConnectionFailed, afterRestart.Status);
        Assert.True(next.IsSuccess);
    }

    [Fact]
    public async Task A_gateway_that_is_not_there_is_a_connection_failure_until_it_is()
    {
        await using var server = new FakeModbusServer();
        await server.Stop();
        await using var client = Client(server.Port);

        var down = await client.ReadAsync(1, InputBlock, Timeout());

        server.Start();
        var up = await client.ReadAsync(1, InputBlock, Timeout());

        Assert.Equal(BlockReadStatus.ConnectionFailed, down.Status);
        Assert.Equal("connection refused", down.Problem);
        Assert.True(up.IsSuccess);
    }

    [Fact]
    public async Task Cancelling_ends_a_request_that_is_waiting_for_its_answer()
    {
        await using var server = new FakeModbusServer { Handler = _ => new ModbusReply.Silence() };
        await using var client = Client(server.Port, responseTimeout: TimeSpan.FromSeconds(20));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var stopwatch = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.ReadAsync(1, InputBlock, cancellation.Token));

        Assert.InRange(stopwatch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task A_cancelled_token_sends_nothing()
    {
        await using var server = new FakeModbusServer();
        await using var client = Client(server.Port);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.ReadAsync(1, InputBlock, new CancellationToken(canceled: true)));

        Assert.Equal(0, server.Connections);
    }

    // --- without a socket: what a failure is called, and what is not a line's failure ---

    [Theory]
    [InlineData(SocketError.ConnectionRefused, "connection refused")]
    [InlineData(SocketError.HostNotFound, "host name not found")]
    [InlineData(SocketError.HostUnreachable, "host unreachable")]
    [InlineData(SocketError.NetworkUnreachable, "host unreachable")]
    [InlineData(SocketError.TimedOut, "connection timed out")]
    [InlineData(SocketError.ConnectionReset, "connection reset")]
    [InlineData(SocketError.AddressNotAvailable, "socket error AddressNotAvailable")]
    public void A_socket_error_gets_a_short_name(SocketError error, string expected)
    {
        var exception = new SocketException((int)error);

        Assert.Equal(expected, ModbusTcpLineClient.DescribeTransportFailure(exception, connecting: true));
        Assert.Equal(
            expected,
            ModbusTcpLineClient.DescribeTransportFailure(new IOException("wrapped", exception), connecting: false));
    }

    [Fact]
    public void Failures_without_a_socket_error_are_named_by_what_was_being_done()
    {
        Assert.Equal(
            "connection timed out",
            ModbusTcpLineClient.DescribeTransportFailure(new TimeoutException(), connecting: true));
        Assert.Equal(
            "connection failed",
            ModbusTcpLineClient.DescribeTransportFailure(new InvalidOperationException(), connecting: true));
        Assert.Equal(
            "connection closed",
            ModbusTcpLineClient.DescribeTransportFailure(new InvalidOperationException(), connecting: false));
    }

    [Fact]
    public async Task A_connect_that_takes_too_long_is_a_connection_failure()
    {
        var connector = new ScriptedConnector { OnConnect = () => throw new TimeoutException() };
        await using var client = new ModbusTcpLineClient(
            new LineOptions { Name = "line1", Host = " gateway.example.lan " },
            connector,
            NullLogger<ModbusTcpLineClient>.Instance);

        var result = await client.ReadAsync(1, InputBlock, Timeout());

        Assert.Equal(BlockReadStatus.ConnectionFailed, result.Status);
        Assert.Equal("connection timed out", result.Problem);
        Assert.Equal(("gateway.example.lan", 502), connector.Target);
        Assert.Equal(TimeSpan.FromSeconds(1), connector.ResponseTimeout);
    }

    [Fact]
    public async Task Something_that_is_not_a_line_failure_is_thrown_and_the_connection_is_replaced()
    {
        var connection = new ScriptedConnection { OnRead = () => throw new NotSupportedException("a defect") };
        var connector = new ScriptedConnector { OnConnect = () => connection };
        await using var client = new ModbusTcpLineClient(
            new LineOptions { Name = "line1", Host = "gateway.example.lan" },
            connector,
            NullLogger<ModbusTcpLineClient>.Instance);

        await Assert.ThrowsAsync<NotSupportedException>(() => client.ReadAsync(1, InputBlock, Timeout()));
        Assert.True(connection.Disposed);

        connector.OnConnect = () => new ScriptedConnection { OnRead = () => new byte[8] };
        Assert.True((await client.ReadAsync(1, InputBlock, Timeout())).IsSuccess);
        Assert.Equal(2, connector.Connects);
    }

    [Fact]
    public async Task Disposing_the_client_closes_its_connection()
    {
        var connection = new ScriptedConnection { OnRead = () => new byte[8] };
        var client = new ModbusTcpLineClient(
            new LineOptions { Name = "line1", Host = "gateway.example.lan" },
            new ScriptedConnector { OnConnect = () => connection },
            NullLogger<ModbusTcpLineClient>.Instance);

        await client.ReadAsync(1, InputBlock, Timeout());
        await client.DisposeAsync();

        Assert.True(connection.Disposed);
    }

    private sealed class ScriptedConnector : IModbusConnector
    {
        public Func<IModbusConnection> OnConnect { get; set; } = () => new ScriptedConnection();

        public int Connects { get; private set; }

        public (string Host, int Port) Target { get; private set; }

        public TimeSpan ResponseTimeout { get; private set; }

        public Task<IModbusConnection> ConnectAsync(
            string host, int port, TimeSpan connectTimeout, TimeSpan responseTimeout, CancellationToken cancellationToken)
        {
            Connects++;
            Target = (host, port);
            ResponseTimeout = responseTimeout;

            try
            {
                return Task.FromResult(OnConnect());
            }
            catch (Exception e)
            {
                return Task.FromException<IModbusConnection>(e);
            }
        }
    }

    private sealed class ScriptedConnection : IModbusConnection
    {
        public Func<byte[]> OnRead { get; set; } = () => [];

        public bool Disposed { get; private set; }

        public Task<ReadOnlyMemory<byte>> ReadAsync(
            byte unitId, RegisterTable table, ushort start, ushort count, CancellationToken cancellationToken)
        {
            try
            {
                return Task.FromResult<ReadOnlyMemory<byte>>(OnRead());
            }
            catch (Exception e)
            {
                return Task.FromException<ReadOnlyMemory<byte>>(e);
            }
        }

        public void Dispose() => Disposed = true;
    }
}
