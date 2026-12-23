using PowerHub.Domain;

namespace PowerHub.Tests.Domain;

public class MeterReadingTests
{
    private static readonly MeterKey Key = MeterKey.Parse("meter1");
    private static readonly DateTimeOffset Moment = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

    private static MeterReading Reading(params (MeterQuantity Quantity, double? Value)[] values)
        => new(Key, Moment, values.Select(value => KeyValuePair.Create(value.Quantity, value.Value)));

    [Fact]
    public void A_reading_keeps_its_meter_and_moment()
    {
        var reading = Reading((MeterQuantity.Voltage, 230.2));

        Assert.Equal(Key, reading.Key);
        Assert.Equal(Moment, reading.Timestamp);
    }

    [Fact]
    public void A_known_value_is_returned()
    {
        var reading = Reading((MeterQuantity.Voltage, 230.2));

        Assert.True(reading.Offers(MeterQuantity.Voltage));
        Assert.True(reading.TryGet(MeterQuantity.Voltage, out var value));
        Assert.Equal(230.2, value);
        Assert.Equal(230.2, reading[MeterQuantity.Voltage]);
    }

    [Fact]
    public void Zero_is_a_value()
    {
        var reading = Reading((MeterQuantity.ActivePower, 0));

        Assert.True(reading.TryGet(MeterQuantity.ActivePower, out var value));
        Assert.Equal(0d, value);
    }

    [Fact]
    public void An_offered_but_unknown_value_is_null_and_not_zero()
    {
        var reading = Reading((MeterQuantity.Voltage, null));

        Assert.True(reading.Offers(MeterQuantity.Voltage));
        Assert.True(reading.TryGet(MeterQuantity.Voltage, out var value));
        Assert.Null(value);
        Assert.Null(reading[MeterQuantity.Voltage]);
    }

    [Fact]
    public void A_quantity_that_is_not_offered_is_absent()
    {
        var reading = Reading((MeterQuantity.Voltage, 230.2));

        Assert.False(reading.Offers(MeterQuantity.Current));
        Assert.False(reading.TryGet(MeterQuantity.Current, out _));
        Assert.Null(reading[MeterQuantity.Current]);
        Assert.Equal([MeterQuantity.Voltage], reading.Quantities);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void A_value_that_is_not_a_finite_number_is_unknown(double value)
    {
        var reading = Reading((MeterQuantity.Voltage, value));

        Assert.True(reading.Offers(MeterQuantity.Voltage));
        Assert.Null(reading[MeterQuantity.Voltage]);
    }

    [Fact]
    public void A_reading_does_not_change_when_its_source_does()
    {
        var source = new Dictionary<MeterQuantity, double?> { [MeterQuantity.Voltage] = 230.2 };
        var reading = new MeterReading(Key, Moment, source);

        source[MeterQuantity.Voltage] = 0;
        source[MeterQuantity.Current] = 1;

        Assert.Equal(230.2, reading[MeterQuantity.Voltage]);
        Assert.False(reading.Offers(MeterQuantity.Current));
    }

    [Fact]
    public void Every_quantity_has_a_unit()
    {
        foreach (var quantity in Enum.GetValues<MeterQuantity>())
        {
            var unit = quantity.Unit();
            Assert.True(Enum.IsDefined(unit), $"{quantity} has no unit");
            Assert.NotNull(unit.Symbol());
        }
    }

    [Theory]
    [InlineData(MeterQuantity.ActivePower, "W")]
    [InlineData(MeterQuantity.ImportActiveEnergy, "kWh")]
    [InlineData(MeterQuantity.ImportReactiveEnergy, "varh")]
    [InlineData(MeterQuantity.TotalReactiveEnergy, "varh")]
    [InlineData(MeterQuantity.PowerFactor, "")]
    public void Units_are_the_ones_the_outputs_declare(MeterQuantity quantity, string symbol)
    {
        Assert.Equal(symbol, quantity.Unit().Symbol());
    }
}
