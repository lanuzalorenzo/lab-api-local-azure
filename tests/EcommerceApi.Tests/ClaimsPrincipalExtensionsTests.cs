using System.Security.Claims;
using EcommerceApi.Identity;
using Xunit;

namespace EcommerceApi.Tests;

public sealed class ClaimsPrincipalExtensionsTests
{
    [Fact]
    public void FindStableUserId_PrefersNameIdentifierThenOidThenSub()
    {
        var all = Principal(
            new Claim(ClaimTypes.NameIdentifier, "name-id"),
            new Claim("oid", "object-id"),
            new Claim("sub", "subject"));
        var oidAndSub = Principal(
            new Claim("oid", "object-id"),
            new Claim("sub", "subject"));
        var onlySub = Principal(new Claim("sub", "subject"));

        Assert.Equal("name-id", all.FindStableUserId());
        Assert.Equal("object-id", oidAndSub.FindStableUserId());
        Assert.Equal("subject", onlySub.FindStableUserId());
    }

    [Fact]
    public void FindStableUserId_IgnoresBlankClaims()
    {
        var principal = Principal(
            new Claim(ClaimTypes.NameIdentifier, " "),
            new Claim("oid", "object-id"));

        Assert.Equal("object-id", principal.FindStableUserId());
    }

    [Fact]
    public void GetStableUserId_ThrowsWhenNoIdentifierExists()
    {
        var principal = Principal(new Claim("name", "display-name"));

        var error = Assert.Throws<InvalidOperationException>(() => principal.GetStableUserId());
        Assert.Contains("stable user identifier", error.Message, StringComparison.Ordinal);
    }

    private static ClaimsPrincipal Principal(params Claim[] claims) =>
        new(new ClaimsIdentity(claims, authenticationType: "Test"));
}
