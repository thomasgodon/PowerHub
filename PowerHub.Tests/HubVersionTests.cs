using PowerHub.Application;

namespace PowerHub.Tests;

public class HubVersionTests
{
    [Fact]
    public void Current_is_a_version_without_build_metadata()
    {
        Assert.False(string.IsNullOrWhiteSpace(HubVersion.Current));
        Assert.DoesNotContain('+', HubVersion.Current);
    }

    [Theory]
    [InlineData("1.2.3", "1.2.3")]
    [InlineData("1.2.3+abc1234", "1.2.3")]
    [InlineData("0.0.0-unstable.gabc1234+abc1234def", "0.0.0-unstable.gabc1234")]
    [InlineData(" 1.2.3 ", "1.2.3")]
    public void Clean_removes_the_commit_suffix(string informational, string expected)
    {
        Assert.Equal(expected, HubVersion.Clean(informational));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("+abc1234")]
    public void Clean_returns_null_when_there_is_no_version(string? informational)
    {
        Assert.Null(HubVersion.Clean(informational));
    }
}
