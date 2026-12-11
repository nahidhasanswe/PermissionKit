using PermissionKit.Abstractions;
using Xunit;
using static PermissionKit.Tests.TestKit;

namespace PermissionKit.Tests;

public class PermissionDiffTests
{
    [Fact]
    public void Computes_additions_and_removals()
    {
        var diff = PermissionDiff.Compute(
            new[] { P("a:read"), P("a:write") },
            new[] { P("a:write"), P("a:delete") });

        Assert.Equal(new[] { P("a:delete") }, diff.ToAdd);
        Assert.Equal(new[] { P("a:read") }, diff.ToRemove);
        Assert.False(diff.IsEmpty);
    }

    [Fact]
    public void Same_sets_are_empty_regardless_of_order_case_and_duplicates()
    {
        var diff = PermissionDiff.Compute(
            new[] { P("a:read"), P("a:write") },
            new[] { P("A:WRITE"), P("a:read"), P("a:read") });
        Assert.True(diff.IsEmpty);
    }
}
