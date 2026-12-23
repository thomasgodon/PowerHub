using PowerHub.Domain;

namespace PowerHub.Tests.Domain;

public class MeterKeyTests
{
    [Theory]
    [InlineData("meter1")]
    [InlineData("a")]
    [InlineData("0")]
    [InlineData("_")]
    [InlineData("heat_pump_2")]
    [InlineData("abcdefghijklmnopqrstuvwxyz012345")] // 32 characters
    public void A_valid_key_is_accepted(string value)
    {
        Assert.True(MeterKey.IsValid(value));
        Assert.True(MeterKey.TryParse(value, out var key));
        Assert.Equal(value, key.Value);
        Assert.Equal(value, key.ToString());
        Assert.Equal(key, MeterKey.Parse(value));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("Meter1")]
    [InlineData("meter 1")]
    [InlineData("meter-1")]
    [InlineData("meter.1")]
    [InlineData("meter/1")]
    [InlineData("mètre")]
    [InlineData("meter1 ")]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456")] // 33 characters
    public void An_invalid_key_is_rejected(string? value)
    {
        Assert.False(MeterKey.IsValid(value));
        Assert.False(MeterKey.TryParse(value, out _));
        Assert.Throws<FormatException>(() => MeterKey.Parse(value));
    }

    [Fact]
    public void Keys_with_the_same_text_are_equal()
    {
        Assert.Equal(MeterKey.Parse("meter1"), MeterKey.Parse("meter1"));
        Assert.NotEqual(MeterKey.Parse("meter1"), MeterKey.Parse("meter2"));
    }

    [Fact]
    public void An_uninitialised_key_has_no_value()
    {
        Assert.Throws<InvalidOperationException>(() => default(MeterKey).Value);
    }
}
