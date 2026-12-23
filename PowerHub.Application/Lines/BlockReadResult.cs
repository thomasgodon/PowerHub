namespace PowerHub.Application.Lines;

/// <summary>How a request for one block ended.</summary>
public enum BlockReadStatus
{
    /// <summary>The device answered with the registers.</summary>
    Success,

    /// <summary>
    /// Nothing usable came back in time: no answer at all, a gateway reporting that the device
    /// did not answer, or an answer that is not the one that was asked for.
    /// </summary>
    NoAnswer,

    /// <summary>
    /// The device answered with a Modbus exception. That is an answer: the device is there, it
    /// refuses this request.
    /// </summary>
    DeviceException,

    /// <summary>The connection to the line could not be opened, or broke.</summary>
    ConnectionFailed,
}

/// <summary>
/// The outcome of reading one block from one device: the bytes, or why there are none. A read
/// never throws for something that happens on a line in normal use; it reports it here.
/// </summary>
public sealed class BlockReadResult
{
    private BlockReadResult(BlockReadStatus status, ReadOnlyMemory<byte> data, int? exceptionCode, string? problem)
    {
        Status = status;
        Data = data;
        ExceptionCode = exceptionCode;
        Problem = problem;
    }

    public BlockReadStatus Status { get; }

    /// <summary>The registers in wire order, two bytes each. Empty unless the read succeeded.</summary>
    public ReadOnlyMemory<byte> Data { get; }

    /// <summary>The Modbus exception code of a <see cref="BlockReadStatus.DeviceException"/>.</summary>
    public int? ExceptionCode { get; }

    /// <summary>A short text for a person ("no answer", "connection refused"); <c>null</c> on success.</summary>
    public string? Problem { get; }

    public bool IsSuccess => Status == BlockReadStatus.Success;

    public static BlockReadResult Success(ReadOnlyMemory<byte> data)
        => new(BlockReadStatus.Success, data, null, null);

    public static BlockReadResult NoAnswer(string problem = "no answer")
        => new(BlockReadStatus.NoAnswer, default, null, problem);

    public static BlockReadResult DeviceException(int code)
        => new(BlockReadStatus.DeviceException, default, code, $"exception {code} ({DescribeException(code)})");

    public static BlockReadResult ConnectionFailed(string problem)
        => new(BlockReadStatus.ConnectionFailed, default, null, problem);

    /// <summary>The name the Modbus specification gives an exception code.</summary>
    private static string DescribeException(int code) => code switch
    {
        1 => "illegal function",
        2 => "illegal data address",
        3 => "illegal data value",
        4 => "device failure",
        5 => "acknowledge",
        6 => "device busy",
        8 => "memory parity error",
        _ => "unknown",
    };

    public override string ToString() => IsSuccess ? $"{Data.Length} bytes" : Problem ?? Status.ToString();
}
