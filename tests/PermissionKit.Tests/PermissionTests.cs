using System;
using PermissionKit.Abstractions;
using Xunit;

namespace PermissionKit.Tests;

public class PermissionTests
{
    [Theory]
    [InlineData("order:read", "order", "read", null)]
    [InlineData("order:read.everyone", "order", "read", "everyone")]
    [InlineData("policy:manage", "policy", "manage", null)]
    public void Parse_round_trips(string text, string resource, string action, string? scope)
    {
        var p = Permission.Parse(text);
        Assert.Equal(resource, p.Resource);
        Assert.Equal(action, p.Action);
        Assert.Equal(scope, p.Scope);
        Assert.Equal(text, p.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("order")]
    [InlineData(":read")]
    [InlineData("order:")]
    [InlineData("order:.scope")]
    [InlineData("order:read.")]
    [InlineData("order:read:x")]
    [InlineData("or der:read")]
    public void TryParse_rejects_malformed(string text)
    {
        Assert.False(Permission.TryParse(text, out var p));
        Assert.Null(p);
        Assert.Throws<FormatException>(() => Permission.Parse(text));
    }

    [Fact]
    public void TryParse_null_is_false() => Assert.False(Permission.TryParse(null, out _));

    [Fact]
    public void Equality_is_case_insensitive_and_hash_consistent()
    {
        var a = Permission.Parse("Order:Read.Everyone");
        var b = Permission.Parse("order:read.everyone");
        Assert.Equal(a, b);
        Assert.True(a == b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, Permission.Parse("order:read"));
    }

    [Fact]
    public void Constructor_validates() =>
        Assert.Throws<ArgumentException>(() => new Permission("order", "re.ad"));
}
