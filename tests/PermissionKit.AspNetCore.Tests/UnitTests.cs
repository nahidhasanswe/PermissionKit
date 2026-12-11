using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using PermissionKit.Abstractions;
using Xunit;

namespace PermissionKit.AspNetCore.Tests;

public class HasPermissionAttributeTests
{
    [Fact]
    public void Builds_a_policy_name_from_normalised_permissions()
    {
        var attribute = new HasPermissionAttribute("order:read.everyone", "order:all");
        Assert.Equal("perm:order:read.everyone order:all", attribute.Policy);
        Assert.Equal(new[] { "order:read.everyone", "order:all" }, attribute.Permissions);
    }

    [Fact]
    public void Rejects_empty_and_malformed_input()
    {
        Assert.Throws<ArgumentException>(() => new HasPermissionAttribute());
        Assert.Throws<ArgumentException>(() => new HasPermissionAttribute("order:all", "garbage"));
    }
}

public class PermissionPolicyProviderTests
{
    private static PermissionPolicyProvider Provider() => new(Options.Create(new AuthorizationOptions()));

    [Fact]
    public async Task Builds_one_cached_policy_with_an_any_of_requirement()
    {
        var provider = Provider();
        var name = new HasPermissionAttribute("order:read.everyone", "order:all").Policy!;

        var policy = await provider.GetPolicyAsync(name);

        Assert.NotNull(policy);
        var requirement = Assert.IsType<PermissionRequirement>(Assert.Single(policy!.Requirements));
        Assert.Equal(2, requirement.AnyOf.Count);
        Assert.Same(policy, await provider.GetPolicyAsync(name));
    }

    [Fact]
    public async Task Other_policy_names_fall_through_to_the_default_provider()
    {
        var options = new AuthorizationOptions();
        options.AddPolicy("custom", p => p.RequireClaim("x"));
        var provider = new PermissionPolicyProvider(Options.Create(options));

        Assert.NotNull(await provider.GetPolicyAsync("custom"));
        Assert.Null(await provider.GetPolicyAsync("unknown"));
        Assert.Null(await provider.GetPolicyAsync("perm:not valid"));
        Assert.NotNull(await provider.GetDefaultPolicyAsync());
    }
}

public class ClaimsPrincipalExtensionTests
{
    private static ClaimsPrincipal Principal(string type, params string[] values) =>
        new(new ClaimsIdentity(values.Select(v => new Claim(type, v)), "test"));

    [Fact]
    public void Reads_permissions_ignoring_invalid_values()
    {
        var principal = Principal("permission", "order:all", "garbage", "ORDER:ALL");
        Assert.Equal(new[] { Permission.Parse("order:all") }, principal.GetPermissions());
    }

    [Fact]
    public void HasPermission_and_HasAnyPermission_are_case_insensitive()
    {
        var principal = Principal("permission", "order:read.everyone");
        Assert.True(principal.HasPermission("ORDER:read.Everyone"));
        Assert.True(principal.HasPermission(Permission.Parse("order:read.everyone")));
        Assert.False(principal.HasPermission("order:all"));
        Assert.True(principal.HasAnyPermission("order:all", "order:read.everyone"));
        Assert.False(principal.HasAnyPermission("garbage"));
        Assert.False(principal.HasPermission("garbage"));
    }

    [Fact]
    public void Custom_claim_type_is_respected()
    {
        var principal = Principal("perm", "order:all");
        Assert.False(principal.HasPermission("order:all"));
        Assert.True(principal.HasPermission("order:all", "perm"));
        Assert.True(principal.HasAnyPermission(new[] { "order:all" }, "perm"));
    }
}

public class ClaimsPrincipalWildcardTests
{
    [Fact]
    public void Wildcards_apply_only_when_options_are_passed()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("permission", "order:all") }, "test"));
        var on = new ScopeWildcardOptions { Enabled = true };

        Assert.False(principal.HasPermission("order:delete"));
        Assert.True(principal.HasPermission("order:delete", wildcards: on));
        Assert.True(principal.HasPermission(Permission.Parse("order:read.own"), wildcards: on));
        Assert.False(principal.HasPermission("policy:manage", wildcards: on));
        Assert.True(principal.HasAnyPermission(new[] { "policy:manage", "order:delete" }, "permission", on));
        Assert.False(principal.HasAnyPermission(new[] { "order:delete" }, "permission"));
    }
}
