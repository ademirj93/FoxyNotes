using FoxyNotes.Application.Models;
using Xunit;

namespace FoxyNotes.UnitTests;

public sealed class SemanticVersionTests
{
    [Theory]
    [InlineData("0.7.0", "0.8.0", -1)]
    [InlineData("1.2.0", "1.10.0", -1)]
    [InlineData("1.0.0-alpha", "1.0.0-beta", -1)]
    [InlineData("1.0.0-rc.1", "1.0.0-rc.2", -1)]
    [InlineData("1.0.0-rc.1", "1.0.0", -1)]
    [InlineData("v1.2.0+build.45", "1.2.0", 0)]
    [InlineData("1.0.3", "1.0.3.1", -1)]
    [InlineData("1.0.3.0", "1.0.3", 0)]
    [InlineData("1.0.3.1", "1.0.4", -1)]
    [InlineData("1.0.3.10", "1.0.3.2", 1)]
    [InlineData("2.0.0", "1.9.9", 1)]
    public void CompareTo_Should_Order_SemVer_Correctly(string left, string right, int expectedSign)
    {
        SemanticVersion a = SemanticVersion.Parse(left);
        SemanticVersion b = SemanticVersion.Parse(right);

        Assert.Equal(expectedSign, Math.Sign(a.CompareTo(b)));
    }

    [Fact]
    public void FourPartVersion_Should_RoundTrip_String_Format_Cleanly()
    {
        Assert.Equal("1.0.3.1", SemanticVersion.Parse("v1.0.3.1").ToString());
        Assert.Equal("1.0.3", SemanticVersion.Parse("1.0.3.0").ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("1.0-")]
    [InlineData("abc.def.ghi")]
    public void TryParse_Should_Reject_Invalid_Versions(string? raw)
    {
        Assert.False(SemanticVersion.TryParse(raw, out _));
    }
}
