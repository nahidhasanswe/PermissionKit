using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using PermissionKit.Abstractions;
using Xunit;
using static PermissionKit.Tests.TestKit;

namespace PermissionKit.Tests;

public class WildcardCoverageTests
{
    private static readonly ScopeWildcardOptions On = new() { Enabled = true };

    [Theory]
    // action wildcard, unscoped: everything of the resource
    [InlineData("order:all", "order:read.everyone", true)]
    [InlineData("order:all", "order:delete", true)]
    [InlineData("ORDER:ALL", "order:read", true)]
    [InlineData("order:all", "policy:manage", false)]            // never crosses resources
    // action wildcard with a concrete scope: every action, that scope only
    [InlineData("order:all.everyone", "order:read.everyone", true)]
    [InlineData("order:all.everyone", "order:delete.everyone", true)]
    [InlineData("order:all.everyone", "order:read.own", false)]
    [InlineData("order:all.everyone", "order:read", false)]
    // scope wildcard: that action, any scope, but not unscoped
    [InlineData("order:read.all", "order:read.everyone", true)]
    [InlineData("order:read.all", "order:read.own", true)]
    [InlineData("order:read.all", "order:read", false)]
    [InlineData("order:read.all", "order:delete.everyone", false)]
    // both wildcards: every action, any scope (not unscoped)
    [InlineData("order:all.all", "order:delete.own", true)]
    [InlineData("order:all.all", "order:delete", false)]
    // no wildcard involved stays exact
    [InlineData("order:read", "order:read", true)]
    [InlineData("order:read", "order:read.everyone", false)]
    [InlineData("order:read.everyone", "order:read", false)]
    public void Covers_follows_the_documented_rules(string granted, string required, bool expected) =>
        Assert.Equal(expected, PermissionWildcards.Covers(P(granted), P(required), On));

    [Theory]
    [InlineData("order:all", "order:read.everyone")]
    [InlineData("order:read.all", "order:read.everyone")]
    public void Disabled_by_default_means_exact_matching(string granted, string required)
    {
        Assert.False(new PermissionKitOptions().ScopeWildcards.Enabled);
        Assert.False(PermissionWildcards.Covers(P(granted), P(required), new PermissionKitOptions().ScopeWildcards));
        Assert.True(PermissionWildcards.Covers(P(granted), P(granted), new ScopeWildcardOptions()));
    }

    [Fact]
    public void Wildcard_names_are_configurable_and_each_rule_can_be_turned_off()
    {
        var custom = new ScopeWildcardOptions { Enabled = true, ActionWildcard = "manage", ScopeWildcard = "any" };
        Assert.True(PermissionWildcards.Covers(P("order:manage"), P("order:delete"), custom));
        Assert.True(PermissionWildcards.Covers(P("order:read.any"), P("order:read.own"), custom));
        Assert.False(PermissionWildcards.Covers(P("order:all"), P("order:delete"), custom));

        var noActionRule = new ScopeWildcardOptions { Enabled = true, ActionWildcard = null };
        Assert.False(PermissionWildcards.Covers(P("order:all"), P("order:delete"), noActionRule));
        Assert.True(PermissionWildcards.Covers(P("order:read.all"), P("order:read.own"), noActionRule));

        var noScopeRule = new ScopeWildcardOptions { Enabled = true, ScopeWildcard = "" };
        Assert.False(PermissionWildcards.Covers(P("order:read.all"), P("order:read.own"), noScopeRule));
        Assert.True(PermissionWildcards.Covers(P("order:all"), P("order:read.own"), noScopeRule));
    }

    [Fact]
    public void Expand_adds_only_covered_declared_permissions()
    {
        var order = new[] { P("order:read"), P("order:read.own"), P("order:read.team"), P("order:delete") };

        var result = PermissionWildcards.Expand(
            new[] { P("order:read.all"), P("report:read") },
            name => name.Equals("order", System.StringComparison.OrdinalIgnoreCase) ? order : null,
            On);

        Assert.Equal(4, result.Count);
        Assert.Contains(P("order:read.own"), result);
        Assert.Contains(P("order:read.team"), result);
        Assert.DoesNotContain(P("order:read"), result);
        Assert.DoesNotContain(P("order:delete"), result);
        Assert.Contains(P("report:read"), result);
    }

    [Fact]
    public void Expand_is_a_plain_copy_when_disabled()
    {
        var result = PermissionWildcards.Expand(new[] { P("order:all") }, _ => new[] { P("order:delete") }, new ScopeWildcardOptions());
        Assert.Equal(new[] { P("order:all") }, result);
    }
}

public class WildcardEvaluationTests
{
    private static async Task<ServiceProvider> SeededAsync(bool enabled)
    {
        var sp = Build(options: o => o.ScopeWildcards.Enabled = enabled);
        var resources = sp.GetRequiredService<IResourceManager>();
        await resources.CreateAsync(Resource("order", "order:all", "order:read.everyone", "order:read.own", "order:delete"));
        await resources.CreateAsync(Resource("report", "report:read", "report:read.own", "report:read.team", "report:all"));
        return sp;
    }

    [Fact]
    public async Task Enabled_user_wildcard_expands_to_every_permission_of_the_resource()
    {
        var sp = await SeededAsync(enabled: true);
        await sp.GetRequiredService<IUserPermissionManager<string>>().SetAsync("u1", new[] { P("order:all") });

        var policy = await sp.GetRequiredService<IPolicyEvaluator<string>>().EvaluateAsync("u1");

        Assert.Equal(4, policy.Permissions.Count);
        Assert.True(policy.HasPermission(P("order:delete")));
        Assert.True(policy.HasPermission(P("order:read.own")));
        Assert.False(policy.HasPermission(P("report:read")));
    }

    [Fact]
    public async Task Disabled_leaves_the_wildcard_as_a_plain_permission()
    {
        var sp = await SeededAsync(enabled: false);
        await sp.GetRequiredService<IUserPermissionManager<string>>().SetAsync("u1", new[] { P("order:all") });

        var policy = await sp.GetRequiredService<IPolicyEvaluator<string>>().EvaluateAsync("u1");

        Assert.Equal(new[] { P("order:all") }, policy.Permissions);
    }

    [Fact]
    public async Task Role_and_default_wildcards_expand_too_and_scope_wildcards_skip_unscoped()
    {
        var sp = await SeededAsync(enabled: true);
        await sp.GetRequiredService<IRolePermissionManager>().SetAsync("auditor", new[] { P("report:all") });
        await sp.GetRequiredService<IDefaultPermissionStore>().SetPermissionsAsync(new[] { P("order:read.everyone") });

        var evaluator = sp.GetRequiredService<IPolicyEvaluator<string>>();
        var auditor = await evaluator.EvaluateAsync(Principal("u1", "auditor"));
        var anonymous = await evaluator.EvaluateAsync(Principal(null));

        Assert.True(auditor.HasPermission(P("report:read.team")));
        Assert.True(auditor.HasPermission(P("report:read")));
        Assert.True(auditor.HasPermission(P("order:read.everyone")));
        Assert.Equal(new[] { P("order:read.everyone") }, anonymous.Permissions);
    }

    [Fact]
    public async Task Default_wildcard_applies_to_anonymous_callers()
    {
        var sp = await SeededAsync(enabled: true);
        await sp.GetRequiredService<IDefaultPermissionStore>().SetPermissionsAsync(new[] { P("report:all") });

        var anonymous = await sp.GetRequiredService<IPolicyEvaluator<string>>().EvaluateAsync(Principal(null));

        Assert.Equal(4, anonymous.Permissions.Count);
        Assert.True(anonymous.HasPermission(P("report:read.own")));
    }

    [Fact]
    public async Task Scope_wildcard_expands_scoped_permissions_only()
    {
        var sp = await SeededAsync(enabled: true);
        await sp.GetRequiredService<IUserPermissionManager<string>>().SetAsync("u1", new[] { P("order:read.everyone") });
        await sp.GetRequiredService<IResourceManager>().UpdateAsync(
            Resource("order", "order:all", "order:read.all", "order:read.everyone", "order:read.own", "order:read"));
        await sp.GetRequiredService<IUserPermissionManager<string>>().SetAsync("u2", new[] { P("order:read.all") });

        var policy = await sp.GetRequiredService<IPolicyEvaluator<string>>().EvaluateAsync("u2");

        Assert.True(policy.HasPermission(P("order:read.own")));
        Assert.True(policy.HasPermission(P("order:read.everyone")));
        Assert.False(policy.HasPermission(P("order:read")));
        Assert.False(policy.HasPermission(P("order:all")));
    }
}
