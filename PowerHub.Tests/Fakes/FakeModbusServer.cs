using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace PowerHub.Tests.Fakes;

/// <summary>One "read registers" request as the server received it.</summary>
internal sealed record ModbusRequest(int Connection, ushort Transaction, byte UnitId, byte Function, ushort Start, ushort Count);

/// <summary>What the server does with a request.</summary>
internal abstract record ModbusReply
{
    /// <summary>Answer with these register bytes.</summary>
    public sealed record Registers(byte[] Data) : ModbusReply;

    /// <summary>Answer with a Modbus exception.</summary>
    public sealed record Exception(byte Code) : ModbusReply;

    /// <summary>Do not answer.</summary>
    public sealed record Silence : ModbusReply;

    /// <summary>Close the connection without answering.</summary>
    public sealed record Close : ModbusReply;
}

/// <summary>
/// A Modbus TCP server on the loopback interface that answers "read registers" requests the way
/// a test tells it to. It stands in for a gateway: no test needs a real one.
/// </summary>
internal sealed class FakeModbusServer : IAsyncDisposable
{
    private readonly ConcurrentQueue<ModbusRequest> _requests = new();
    private readonly ConcurrentBag<TcpClient> _clients = [];
    private TcpListener? _listener;
    private CancellationTokenSource? _stopping;
    private Task _accepting = Task.CompletedTask;
    private int _connections;

    public FakeModbusServer()
    {
        Start();
    }

    /// <summary>The port the server listens on; stays the same over <see cref="Stop"/> and <see cref="Start"/>.</summary>
    public int Port { get; private set; }

    /// <summary>Decides the reply to a request. Default: registers that are all zero.</summary>
    public Func<ModbusRequest, ModbusReply> Handler { get; set; } =
        request => new ModbusReply.Registers(new byte[request.Count * 2]);

    public IReadOnlyList<ModbusRequest> Requests => [.. _requests];

    /// <summary>How many connections were accepted since the server was created.</summary>
    public int Connections => Volatile.Read(ref _connections);

    public void Start()
    {
        var listener = new TcpListener(IPAddress.Loopback, Port);
        listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        listener.Start();

        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _listener = listener;
        _stopping = new CancellationTokenSource();
        _accepting = AcceptAsync(listener, _stopping.Token);
    }

    /// <summary>Stops listening and closes every open connection, as a gateway that loses power does.</summary>
    public async Task Stop()
    {
        if (_listener is null)
        {
            return;
        }

        await _stopping!.CancelAsync();
        _listener.Stop();
        _listener = null;

        while (_clients.TryTake(out var client))
        {
            client.Dispose();
        }

        await _accepting;
    }

    private async Task AcceptAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        var serving = new List<Task>();
        try
        {
            while (true)
            {
                var client = await listener.AcceptTcpClientAsync(cancellationToken);
                _clients.Add(client);
                serving.Add(ServeAsync(client, Interlocked.Increment(ref _connections), cancellationToken));
            }
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // Stopped.
        }

        await Task.WhenAll(serving);
    }

    private async Task ServeAsync(TcpClient client, int connection, CancellationToken cancellationToken)
    {
        try
        {
            var stream = client.GetStream();
            var frame = new byte[12]; // MBAP header (7) + function (1) + start (2) + count (2)

            while (true)
            {
                await stream.ReadExactlyAsync(frame, cancellationToken);

                var request = new ModbusRequest(
                    connection,
                    BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(0, 2)),
                    frame[6],
                    frame[7],
                    BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(8, 2)),
                    BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(10, 2)));
                _requests.Enqueue(request);

                switch (Handler(request))
                {
                    case ModbusReply.Registers registers:
                        await stream.WriteAsync(
                            Frame(request, [request.Function, (byte)registers.Data.Length, .. registers.Data]),
                            cancellationToken);
                        break;

                    case ModbusReply.Exception exception:
                        await stream.WriteAsync(
                            Frame(request, [(byte)(request.Function | 0x80), exception.Code]),
                            cancellationToken);
                        break;

                    case ModbusReply.Close:
                        client.Dispose();
                        return;

                    case ModbusReply.Silence:
                        break;
                }
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or SocketException
                                      or ObjectDisposedException or EndOfStreamException)
        {
            // The client went away, or the server stopped.
        }
    }

    private static byte[] Frame(ModbusRequest request, byte[] pdu)
    {
        var frame = new byte[7 + pdu.Length];
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(0, 2), request.Transaction);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4, 2), (ushort)(pdu.Length + 1));
        frame[6] = request.UnitId;
        pdu.CopyTo(frame, 7);
        return frame;
    }

    public async ValueTask DisposeAsync()
    {
        await Stop();
    }
}
