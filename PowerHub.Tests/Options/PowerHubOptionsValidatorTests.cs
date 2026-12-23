using PowerHub.Application.Options;

namespace PowerHub.Tests.Options;

public class PowerHubOptionsValidatorTests
{
    private static readonly string[] SupportedTypes = ["SDM120M"];

    private static IReadOnlyList<string> Validate(PowerHubOptions options)
        => PowerHubOptionsValidator.Validate(options, SupportedTypes);

    private static PowerHubOptions Hub(params LineOptions[] lines) => new() { Lines = [.. lines] };

    private static LineOptions Line(string name = "line1", string host = "gateway.example.lan", params DeviceOptions[] devices)
        => new() { Name = name, Host = host, Devices = [.. devices] };

    private static DeviceOptions Device(string key = "meter1", int unitId = 1, string type = "SDM120M")
        => new() { Key = key, UnitId = unitId, Type = type };

    private static void AssertSingle(string expected, IReadOnlyList<string> errors)
        => Assert.Equal([expected], errors);

    [Fact]
    public void No_lines_is_valid()
    {
        Assert.Empty(Validate(new PowerHubOptions()));
    }

    [Fact]
    public void A_complete_installation_is_valid()
    {
        var options = Hub(
            Line("line1", "gateway.example.lan", Device("meter1", 1), Device("meter2", 2)),
            Line("line2", "gateway2.example.lan", Device("meter3", 1)));

        Assert.Empty(Validate(options));
    }

    [Fact]
    public void The_type_is_compared_without_regard_to_case()
    {
        Assert.Empty(Validate(Hub(Line(devices: Device(type: "sdm120m")))));
    }

    [Fact]
    public void The_same_unit_id_on_two_lines_is_valid()
    {
        var options = Hub(
            Line("line1", devices: Device("meter1", 1)),
            Line("line2", devices: Device("meter2", 1)));

        Assert.Empty(Validate(options));
    }

    // --- line ---

    [Fact]
    public void A_line_needs_a_name()
    {
        AssertSingle("Lines[0]: Name is required.", Validate(Hub(Line(name: " "))));
    }

    [Fact]
    public void A_line_name_is_unique()
    {
        AssertSingle(
            "Lines[1] (Line1): Name 'Line1' is already used by Lines[0] (line1).",
            Validate(Hub(Line("line1"), Line("Line1"))));
    }

    [Fact]
    public void A_line_protocol_must_be_supported()
    {
        var line = new LineOptions { Name = "line1", Host = "gateway.example.lan", Protocol = "RtuOverTcp" };

        AssertSingle(
            "Lines[0] (line1): Protocol 'RtuOverTcp' is not supported. Supported: ModbusTcp.",
            Validate(Hub(line)));
    }

    [Fact]
    public void An_enabled_line_needs_a_host()
    {
        AssertSingle("Lines[0] (line1): Host is required for an enabled line.", Validate(Hub(Line(host: ""))));
    }

    [Fact]
    public void A_disabled_line_may_have_no_host()
    {
        var line = new LineOptions { Name = "line1", Enabled = false, Devices = [Device()] };

        Assert.Empty(Validate(Hub(line)));
    }

    [Fact]
    public void A_disabled_line_is_checked_for_everything_else()
    {
        var line = new LineOptions { Name = "line1", Enabled = false, Devices = [Device(unitId: 0)] };

        AssertSingle(
            "Lines[0] (line1).Devices[0] (meter1): UnitId 0 is not a Modbus address (1 to 247).",
            Validate(Hub(line)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(65536)]
    public void A_line_port_must_be_a_port_number(int port)
    {
        var line = new LineOptions { Name = "line1", Host = "gateway.example.lan", Port = port };

        AssertSingle($"Lines[0] (line1): Port {port} is not a port number (1 to 65535).", Validate(Hub(line)));
    }

    [Fact]
    public void A_poll_interval_has_a_minimum()
    {
        var line = new LineOptions { Name = "line1", Host = "gateway.example.lan", PollInterval = TimeSpan.Zero };

        AssertSingle(
            "Lines[0] (line1): PollInterval 00:00:00 is too short (at least 00:00:00.1000000).",
            Validate(Hub(line)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_slow_poll_interval_is_longer_than_zero(int seconds)
    {
        var line = new LineOptions
        {
            Name = "line1", Host = "gateway.example.lan", SlowPollInterval = TimeSpan.FromSeconds(seconds),
        };

        AssertSingle(
            $"Lines[0] (line1): SlowPollInterval {TimeSpan.FromSeconds(seconds)} must be longer than zero. Leave it out to read every value every round.",
            Validate(Hub(line)));
    }

    [Fact]
    public void A_slow_poll_interval_shorter_than_the_poll_interval_is_valid()
    {
        // It means "every round", like leaving it out.
        var line = new LineOptions
        {
            Name = "line1", Host = "gateway.example.lan", PollInterval = TimeSpan.FromMinutes(1),
            SlowPollInterval = TimeSpan.FromSeconds(10),
        };

        Assert.Empty(Validate(Hub(line)));
    }

    [Fact]
    public void Without_a_slow_poll_interval_a_line_is_valid_and_reads_everything_every_round()
    {
        var line = new LineOptions { Name = "line1", Host = "gateway.example.lan" };

        Assert.Null(line.SlowPollInterval);
        Assert.Empty(Validate(Hub(line)));
    }

    [Fact]
    public void A_response_timeout_has_a_minimum()
    {
        var line = new LineOptions
        {
            Name = "line1", Host = "gateway.example.lan", ResponseTimeout = TimeSpan.FromMilliseconds(50),
        };

        AssertSingle(
            "Lines[0] (line1): ResponseTimeout 00:00:00.0500000 is too short (at least 00:00:00.1000000).",
            Validate(Hub(line)));
    }

    [Fact]
    public void An_offline_retry_interval_is_longer_than_zero()
    {
        var line = new LineOptions
        {
            Name = "line1", Host = "gateway.example.lan", OfflineRetryInterval = TimeSpan.Zero,
        };

        AssertSingle(
            "Lines[0] (line1): OfflineRetryInterval 00:00:00 must be longer than zero.",
            Validate(Hub(line)));
    }

    // --- device ---

    [Fact]
    public void A_device_needs_a_key()
    {
        AssertSingle(
            "Lines[0] (line1).Devices[0]: Key is required (1 to 32 characters: lower-case letters (a-z), digits and '_').",
            Validate(Hub(Line(devices: Device(key: "")))));
    }

    [Theory]
    [InlineData("Meter1")]
    [InlineData("meter 1")]
    [InlineData("meter-1")]
    public void A_device_key_has_a_fixed_shape(string key)
    {
        AssertSingle(
            $"Lines[0] (line1).Devices[0] ({key}): Key '{key}' is not valid (1 to 32 characters: lower-case letters (a-z), digits and '_').",
            Validate(Hub(Line(devices: Device(key: key)))));
    }

    [Fact]
    public void A_device_key_is_unique_in_the_whole_hub()
    {
        var options = Hub(
            Line("line1", devices: Device("meter1", 1)),
            Line("line2", devices: Device("meter1", 1)));

        AssertSingle(
            "Lines[1] (line2).Devices[0] (meter1): Key 'meter1' is already used by Lines[0] (line1).Devices[0] (meter1). A key is unique in the whole hub.",
            Validate(options));
    }

    [Fact]
    public void A_device_needs_a_type()
    {
        AssertSingle(
            "Lines[0] (line1).Devices[0] (meter1): Type is required. Supported: SDM120M.",
            Validate(Hub(Line(devices: Device(type: "")))));
    }

    [Fact]
    public void An_unknown_type_lists_the_supported_ones()
    {
        AssertSingle(
            "Lines[0] (line1).Devices[0] (meter1): Type 'SDM630' is not supported. Supported: SDM120M.",
            Validate(Hub(Line(devices: Device(type: "SDM630")))));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(248)]
    public void A_unit_id_is_a_modbus_address(int unitId)
    {
        AssertSingle(
            $"Lines[0] (line1).Devices[0] (meter1): UnitId {unitId} is not a Modbus address (1 to 247).",
            Validate(Hub(Line(devices: Device(unitId: unitId)))));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(247)]
    public void The_ends_of_the_address_range_are_valid(int unitId)
    {
        Assert.Empty(Validate(Hub(Line(devices: Device(unitId: unitId)))));
    }

    [Fact]
    public void A_unit_id_is_unique_on_its_line()
    {
        AssertSingle(
            "Lines[0] (line1).Devices[1] (meter2): UnitId 1 is already used by meter1.",
            Validate(Hub(Line(devices: [Device("meter1", 1), Device("meter2", 1)]))));
    }

    [Fact]
    public void A_disabled_device_is_checked_like_an_enabled_one()
    {
        var device = new DeviceOptions { Key = "meter1", UnitId = 1, Type = "nothing", Enabled = false };

        AssertSingle(
            "Lines[0] (line1).Devices[0] (meter1): Type 'nothing' is not supported. Supported: SDM120M.",
            Validate(Hub(Line(devices: device))));
    }

    // --- all at once ---

    [Fact]
    public void Every_problem_is_reported_not_only_the_first()
    {
        var options = Hub(
            new LineOptions { Name = "line1", Host = "", Port = 0, Devices = [Device("Meter 1", 300, "SDM630")] });

        var errors = Validate(options);

        Assert.Equal(5, errors.Count);
        Assert.Contains(errors, error => error.Contains("Host is required"));
        Assert.Contains(errors, error => error.Contains("Port 0"));
        Assert.Contains(errors, error => error.Contains("Key 'Meter 1' is not valid"));
        Assert.Contains(errors, error => error.Contains("Type 'SDM630' is not supported"));
        Assert.Contains(errors, error => error.Contains("UnitId 300"));
    }

    [Fact]
    public void Without_any_driver_the_message_says_so()
    {
        var errors = PowerHubOptionsValidator.Validate(Hub(Line(devices: Device())), []);

        AssertSingle("Lines[0] (line1).Devices[0] (meter1): Type 'SDM120M' is not supported. Supported: none.", errors);
    }
}
