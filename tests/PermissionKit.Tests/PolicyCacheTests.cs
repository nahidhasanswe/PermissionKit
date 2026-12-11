using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using PermissionKit.Abstractions;
using Xunit;
using static PermissionKit.Tests.TestKit;

namespace PermissionKit.Tests;

public class PolicyCacheTests
{
    public static IEnumerable<object[]> Caches()
    {
        var options = Options.Create(new PermissionKitOptions());
        yield return new object[] { new MemoryPolicyCache<string>(new MemoryCache(new MemoryCacheOptions()), options) };
        yield return new object[] { new DistributedPolicyCache<string>(
            new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())), options) };
    }

    private static PolicyResult<string> Policy(string user) =>
        new(user, new[] { "admin" }, new[] { P("order:all"), P("order:read.everyone") });

    private static async Task Put(IPolicyCache<string> cache, string user)
    {
        var version = await cache.GetVersionAsync(user);
        await cache.SetAsync(user, Policy(user), version);
    }

    private static async Task<PolicyResult<string>?> Read(IPolicyCache<string> cache, string user) =>
        await cache.GetAsync(user, await cache.GetVersionAsync(user));

    [Theory, MemberData(nameof(Caches))]
    public async Task Round_trips_a_policy(IPolicyCache<string> cache)
    {
        Assert.Null(await Read(cache, "u1"));
        await Put(cache, "u1");

        var hit = await Read(cache, "u1");
        Assert.NotNull(hit);
        Assert.Equal("u1", hit!.UserId);
        Assert.Equal(new[] { "admin" }, hit.Roles);
        Assert.True(hit.HasPermission(P("order:read.everyone")));
    }

    [Theory, MemberData(nameof(Caches))]
    public async Task InvalidateUser_removes_only_that_user(IPolicyCache<string> cache)
    {
        await Put(cache, "u1");
        await Put(cache, "u2");

        await cache.InvalidateUserAsync("u1");

        Assert.Null(await Read(cache, "u1"));
        Assert.NotNull(await Read(cache, "u2"));
    }

    [Theory, MemberData(nameof(Caches))]
    public async Task InvalidateAll_removes_everything_and_cache_stays_usable(IPolicyCache<string> cache)
    {
        await Put(cache, "u1");
        await Put(cache, "u2");

        await cache.InvalidateAllAsync();

        Assert.Null(await Read(cache, "u1"));
        Assert.Null(await Read(cache, "u2"));

        await Put(cache, "u1");
        Assert.NotNull(await Read(cache, "u1"));
    }

    public static IEnumerable<object[]> NoCacheDuration()
    {
        var off = Options.Create(new PermissionKitOptions { CacheDuration = TimeSpan.Zero });
        yield return new object[] { new MemoryPolicyCache<string>(new MemoryCache(new MemoryCacheOptions()), off) };
        yield return new object[] { new DistributedPolicyCache<string>(
            new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())), off) };
    }

    [Theory, MemberData(nameof(NoCacheDuration))]
    public async Task Zero_duration_disables_caching(IPolicyCache<string> cache)
    {
        await Put(cache, "u1");
        Assert.Null(await Read(cache, "u1"));
    }

    [Theory, MemberData(nameof(Caches))]
    public async Task A_policy_loaded_before_an_invalidation_is_never_served_afterwards(IPolicyCache<string> cache)
    {
        // A request snapshots the version, loads (stale) grants, an admin revokes and invalidates, then the request caches.
        var version = await cache.GetVersionAsync("u1");
        await cache.InvalidateUserAsync("u1");
        await cache.SetAsync("u1", Policy("u1"), version);
        Assert.Null(await Read(cache, "u1"));

        var all = await cache.GetVersionAsync("u2");
        await cache.InvalidateAllAsync();
        await cache.SetAsync("u2", Policy("u2"), all);
        Assert.Null(await Read(cache, "u2"));

        await Put(cache, "u1");   // a request that starts after the invalidation caches normally
        Assert.NotNull(await Read(cache, "u1"));
    }

    [Fact]
    public async Task Distributed_cache_treats_a_corrupt_entry_as_a_miss_and_survives_a_lost_generation()
    {
        var store = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var cache = new DistributedPolicyCache<string>(store, Options.Create(new PermissionKitOptions()));
        await Put(cache, "u1");

        var version = await cache.GetVersionAsync("u1");
        await store.SetAsync($"permissionkit:{typeof(string).FullName}:policy:{version.Split('.')[0]}:u1", new byte[] { 1, 2, 3 });
        Assert.Null(await Read(cache, "u1"));

        await Put(cache, "u1");
        Assert.NotNull(await Read(cache, "u1"));
        // The cache server evicts the generation key: old entries must not come back, a fresh one is created.
        await store.RemoveAsync($"permissionkit:{typeof(string).FullName}:generation");
        Assert.Null(await Read(cache, "u1"));
        await Put(cache, "u1");
        Assert.NotNull(await Read(cache, "u1"));
    }

    [Fact]
    public async Task Distributed_cache_user_invalidation_survives_losing_the_user_token()
    {
        var store = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var cache = new DistributedPolicyCache<string>(store, Options.Create(new PermissionKitOptions()));
        await Put(cache, "u1");
        await cache.InvalidateUserAsync("u1");
        // The cache server evicts the per-user token: the deleted entry must still be gone.
        await store.RemoveAsync($"permissionkit:{typeof(string).FullName}:user:u1");
        Assert.Null(await Read(cache, "u1"));
    }

    [Fact]
    public async Task Distributed_cache_ignores_a_late_write_from_before_an_invalidation_even_if_the_user_token_is_evicted()
    {
        var store = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var cache = new DistributedPolicyCache<string>(store, Options.Create(new PermissionKitOptions()));

        var begun = await cache.GetVersionAsync("u1");          // request A starts and loads the old data
        await cache.InvalidateUserAsync("u1");                  // the user's grants change
        await store.RemoveAsync($"permissionkit:{typeof(string).FullName}:user:u1"); // the new token is evicted
        await cache.SetAsync("u1", Policy("u1"), begun);        // request A finishes and writes the old data

        Assert.Null(await Read(cache, "u1"));
        await Put(cache, "u1");                                  // a request that starts afterwards caches normally
        Assert.NotNull(await Read(cache, "u1"));
    }

    [Fact]
    public async Task Distributed_cache_user_invalidation_leaves_other_users_cached()
    {
        var store = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var cache = new DistributedPolicyCache<string>(store, Options.Create(new PermissionKitOptions()));
        await Put(cache, "u1");
        await Put(cache, "u2");

        await cache.InvalidateUserAsync("u1");
        await store.RemoveAsync($"permissionkit:{typeof(string).FullName}:user:u1");

        Assert.Null(await Read(cache, "u1"));
        Assert.NotNull(await Read(cache, "u2"));
    }
}
