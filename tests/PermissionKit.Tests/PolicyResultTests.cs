using System.Collections.Generic;
using PermissionKit.Abstractions;
using Xunit;

namespace PermissionKit.Tests;

public class PolicyResultTests
{
    private static PolicyResult<string> Make() => new(
        "u1",
        new List<string> { "admin" },
        new List<Permission> { Permission.Parse("order:read.everyone"), Permission.Parse("order:all") });

    [Fact]
    public void HasPermission_matches_case_insensitively() =>
        Assert.True(Make().HasPermission(Permission.Parse("ORDER:ALL")));

    [Fact]
    public void HasAnyPermission_true_when_one_matches_and_ignores_garbage()
    {
        var p = Make();
        Assert.True(p.HasAnyPermission("garbage", "order:read.everyone"));
        Assert.False(p.HasAnyPermission("garbage", "order:delete"));
        Assert.False(p.HasAnyPermission());
    }
}
