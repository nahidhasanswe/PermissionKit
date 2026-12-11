using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using PermissionKit.Abstractions;
using PermissionKit.InMemory;
using Xunit;
using static PermissionKit.Tests.TestKit;

namespace PermissionKit.Tests;

public class PolicyEvaluatorTests
{
    [Fact]
    public async Task Merges_default_user_and_role_permissions_without_duplicates()
    {
        var sp = Build();
        await SeedAsync(sp);
        await sp.GetRequiredService<IDefaultPermissionStore>().SetPermissionsAsync(new[] { P("order:read.everyone") });
        await sp.GetRequiredService<IUserPermissionManager<string>>().SetAsync("u1", new[] { P("order:delete"), P("order:all") });
        await sp.GetRequiredService<IRolePermissionManager>().SetAsync("admin", new[] { P("order:all"), P("policy:manage") });

        var policy = await sp.GetRequiredService<IPolicyEvaluator<string>>()
            .EvaluateAsync(Principal("u1", "admin", "admin"));

        Assert.Equal("u1", policy.UserId);
        Assert.Equal(new[] { "admin" }, policy.Roles);
        Assert.Equal(4, policy.Permissions.Count);
        Assert.True(policy.HasPermission(P("policy:manage")));
        Assert.True(policy.HasPermission(P("order:read.everyone")));
    }

    [Fact]
    public async Task Anonymous_gets_default_permissions_only()
    {
        var sp = Build();
        await SeedAsync(sp);
        await sp.GetRequiredService<IDefaultPermissionStore>().SetPermissionsAsync(new[] { P("order:read.everyone") });

        var policy = await sp.GetRequiredService<IPolicyEvaluator<string>>().EvaluateAsync(Principal(null, "admin"));

        Assert.Null(policy.UserId);
        Assert.Empty(policy.Roles);
        Assert.Equal(new[] { P("order:read.everyone") }, policy.Permissions);
    }

    [Fact]
    public async Task Role_resolver_takes_precedence_over_role_claims()
    {
        var resolver = new InMemoryUserRoleResolver<string>();
        resolver.SetRoles("u1", "editor");
        var sp = Build(services: s => s.AddSingleton<IUserRoleResolver<string>>(resolver));
        await SeedAsync(sp);
        var roles = sp.GetRequiredService<IRolePermissionManager>();
        await roles.SetAsync("editor", new[] { P("order:all") });
        await roles.SetAsync("admin", new[] { P("policy:manage") });

        var policy = await sp.GetRequiredService<IPolicyEvaluator<string>>().EvaluateAsync(Principal("u1", "admin"));

        Assert.Equal(new[] { "editor" }, policy.Roles);
        Assert.True(policy.HasPermission(P("order:all")));
        Assert.False(policy.HasPermission(P("policy:manage")));
    }

    [Fact]
    public async Task Evaluate_by_user_id_without_principal_uses_no_claim_roles()
    {
        var sp = Build();
        await SeedAsync(sp);
        await sp.GetRequiredService<IUserPermissionManager<string>>().SetAsync("u1", new[] { P("order:all") });

        var policy = await sp.GetRequiredService<IPolicyEvaluator<string>>().EvaluateAsync("u1");

        Assert.Equal(new[] { P("order:all") }, policy.Permissions);
        Assert.Empty(policy.Roles);
    }

    [Fact]
    public async Task Policy_is_cached_until_a_manager_write_invalidates_it()
    {
        var sp = Build();
        await SeedAsync(sp);
        var evaluator = sp.GetRequiredService<IPolicyEvaluator<string>>();
        var users = sp.GetRequiredService<IUserPermissionManager<string>>();
        var roles = sp.GetRequiredService<IRolePermissionManager>();

        await users.SetAsync("u1", new[] { P("order:all") });
        await users.SetAsync("u2", new[] { P("order:all") });
        Assert.Single((await evaluator.EvaluateAsync(Principal("u1"))).Permissions);
        Assert.Single((await evaluator.EvaluateAsync(Principal("u2"))).Permissions);

        // Writing to the store directly (bypassing the managers) flushes the whole cache.
        await sp.GetRequiredService<IUserPermissionStore<string>>().SetPermissionsAsync("u1", new[] { P("order:all"), P("order:delete") });
        Assert.Equal(2, (await evaluator.EvaluateAsync(Principal("u1"))).Permissions.Count);
        Assert.Single((await evaluator.EvaluateAsync(Principal("u2"))).Permissions);

        // A user write through the manager invalidates that user only.
        var cache = sp.GetRequiredService<IPolicyCache<string>>();
        await users.SetAsync("u2", new[] { P("order:all"), P("order:delete") });
        Assert.NotNull(await cache.GetAsync("u1", await cache.GetVersionAsync("u1")));
        Assert.Null(await cache.GetAsync("u2", await cache.GetVersionAsync("u2")));
        Assert.Equal(2, (await evaluator.EvaluateAsync(Principal("u2"))).Permissions.Count);

        // A role write invalidates everyone.
        await roles.SetAsync("admin", new[] { P("policy:manage") });
        Assert.Null(await cache.GetAsync("u1", await cache.GetVersionAsync("u1")));
    }

    [Fact]
    public async Task A_direct_write_to_any_store_flushes_the_whole_cache()
    {
        var sp = Build();
        await SeedAsync(sp);
        var evaluator = sp.GetRequiredService<IPolicyEvaluator<string>>();
        var cache = sp.GetRequiredService<IPolicyCache<string>>();

        var writes = new System.Func<Task>[]
        {
            () => sp.GetRequiredService<IDefaultPermissionStore>().SetPermissionsAsync(new[] { P("order:read.everyone") }),
            () => sp.GetRequiredService<IRolePermissionStore>().SetPermissionsAsync("admin", new[] { P("order:all") }),
            () => sp.GetRequiredService<IRolePermissionStore>().RemoveRoleAsync("admin"),
            () => sp.GetRequiredService<IUserPermissionStore<string>>().SetPermissionsAsync("u2", new[] { P("order:all") }),
            () => sp.GetRequiredService<IUserPermissionStore<string>>().RemoveAsync("u2"),
            () => sp.GetRequiredService<IResourceStore>().UpdateAsync(new PermissionResource("order",
                new[] { P("order:all"), P("order:delete"), P("order:read.everyone") })),
            () => sp.GetRequiredService<IResourceStore>().CreateAsync(new PermissionResource("invoice", new[] { P("invoice:all") })),
            () => sp.GetRequiredService<IResourceStore>().DeleteAsync("invoice"),
        };

        foreach (var write in writes)
        {
            await evaluator.EvaluateAsync(Principal("u1"));
            Assert.NotNull(await cache.GetAsync("u1", await cache.GetVersionAsync("u1")));

            await write();

            Assert.Null(await cache.GetAsync("u1", await cache.GetVersionAsync("u1")));
        }
    }

    [Fact]
    public async Task Evaluating_by_user_id_without_a_role_source_bypasses_the_cache()
    {
        var sp = Build();
        await SeedAsync(sp);
        var evaluator = sp.GetRequiredService<IPolicyEvaluator<string>>();
        await sp.GetRequiredService<IRolePermissionManager>().SetAsync("admin", new[] { P("policy:manage") });

        // A principal call caches a policy built from its role claims ...
        Assert.True((await evaluator.EvaluateAsync(Principal("u1", "admin"))).HasPermission(P("policy:manage")));
        // ... which a role-less user-id call must neither read (stale token roles) nor overwrite.
        var byId = await evaluator.EvaluateAsync("u1");
        Assert.False(byId.HasPermission(P("policy:manage")));
        Assert.True((await evaluator.EvaluateAsync(Principal("u1", "admin"))).HasPermission(P("policy:manage")));
    }

    [Fact]
    public async Task Anonymous_results_are_flagged()
    {
        var sp = Build();
        var evaluator = sp.GetRequiredService<IPolicyEvaluator<string>>();
        Assert.True((await evaluator.EvaluateAsync(Principal(null))).IsAnonymous);
        Assert.False((await evaluator.EvaluateAsync(Principal("u1"))).IsAnonymous);
    }

    [Fact]
    public async Task Checker_delegates_to_policy()
    {
        var sp = Build();
        await SeedAsync(sp);
        await sp.GetRequiredService<IUserPermissionManager<string>>().SetAsync("u1", new[] { P("order:all") });
        var checker = sp.GetRequiredService<IPermissionChecker<string>>();

        Assert.True(await checker.HasPermissionAsync("u1", P("order:all")));
        Assert.False(await checker.HasPermissionAsync(Principal("u1"), P("order:delete")));
        Assert.True(await checker.HasAnyPermissionAsync(Principal("u1"), new[] { "order:delete", "order:all" }));
        Assert.False(await checker.HasAnyPermissionAsync(Principal(null), new[] { "order:all" }));
    }
}

public class RoleClaimCacheTests
{
    [Fact]
    public async Task Cached_policy_is_ignored_when_the_callers_role_claims_changed()
    {
        var sp = TestKit.Build();
        await TestKit.SeedAsync(sp);
        await sp.GetRequiredService<IRolePermissionManager>().SetAsync("admin", new[] { TestKit.P("policy:manage") });
        var evaluator = sp.GetRequiredService<IPolicyEvaluator<string>>();

        var admin = await evaluator.EvaluateAsync(TestKit.Principal("u1", "admin"));
        var demoted = await evaluator.EvaluateAsync(TestKit.Principal("u1"));
        var again = await evaluator.EvaluateAsync(TestKit.Principal("u1"));

        Assert.True(admin.HasPermission(TestKit.P("policy:manage")));
        Assert.False(demoted.HasPermission(TestKit.P("policy:manage")));
        Assert.Same(demoted, again);
    }
}
