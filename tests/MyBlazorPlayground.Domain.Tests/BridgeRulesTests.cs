using MyBlazorPlayground.Domain.Bridge;

namespace MyBlazorPlayground.Domain.Tests;

public sealed class BridgeRulesTests
{
    [Theory]
    [InlineData("a", true)]
    [InlineData("mesh-notes", true)]
    [InlineData("v2", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("-a", false)]
    [InlineData("a-", false)]
    [InlineData("Mesh", false)]
    [InlineData("a/b", false)]
    [InlineData("a b", false)]
    [InlineData("é", false)]
    public void NamesAreShortLowercaseSlugs(string? name, bool valid) => Assert.Equal(valid, BridgeRules.IsName(name));

    [Fact]
    public void NamesHaveALengthLimit()
    {
        Assert.True(BridgeRules.IsName(new string('a', BridgeRules.MaxNameLength)));
        Assert.False(BridgeRules.IsName(new string('a', BridgeRules.MaxNameLength + 1)));
    }

    [Fact]
    public void CursorsRoundTrip()
    {
        var cursor = new BridgeCursor(Guid.NewGuid(), 42);
        Assert.True(BridgeCursor.TryParse(cursor.ToString(), out var parsed));
        Assert.Equal(cursor, parsed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("42")]
    [InlineData("0b0e7c1e6f0c4a539d550a4c1b1f2d3e")]
    [InlineData("0b0e7c1e6f0c4a539d550a4c1b1f2d3e.")]
    [InlineData("0b0e7c1e6f0c4a539d550a4c1b1f2d3e.-1")]
    [InlineData("0b0e7c1e6f0c4a539d550a4c1b1f2d3e.1.2")]
    [InlineData("0b0e7c1e6f0c4a539d550a4c1b1f2d3e.99999999999999999999")]
    public void DamagedCursorsAreRefused(string? value) => Assert.False(BridgeCursor.TryParse(value, out _));

    [Fact]
    public void ChannelLimitsAreChecked()
    {
        Assert.Null(BridgeRules.Validate("app", "records", "", 1024, 1024 * 1024));
        Assert.NotNull(BridgeRules.Validate("App", "records", "", 1024, 1024 * 1024));
        Assert.NotNull(BridgeRules.Validate("app", "", "", 1024, 1024 * 1024));
        Assert.NotNull(BridgeRules.Validate("app", "records", new string('x', 301), 1024, 1024 * 1024));
        Assert.NotNull(BridgeRules.Validate("app", "records", "", 10, 1024 * 1024));
        Assert.NotNull(BridgeRules.Validate("app", "records", "", 8 * 1024 * 1024, 1024 * 1024 * 1024));
        Assert.NotNull(BridgeRules.Validate("app", "records", "", 2 * 1024 * 1024, 1024 * 1024));
    }
}
