using System;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PermissionKit.Abstractions;
using PermissionKit.InMemory;
using Xunit;
using static PermissionKit.Tests.TestKit;

namespace PermissionKit.Tests;

public class BuilderTests
{
    [Fact]
    public async Task Validator_reports_every_missing_store()
    {
        var sc = new ServiceCollection();
        sc.AddPermissionKit<string>();
        using var sp = sc.BuildServiceProvider();

        var missing = PermissionKitStartupValidator<string>.FindMissing(sp.GetRequiredService<IServiceProviderIsService>());

        Assert.Equal(4, missing.Count);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new PermissionKitStartupValidator<string>(sp.GetRequiredService<IServiceProviderIsService>())
                .StartAsync(CancellationToken.None));
        Assert.Contains("IResourceStore", ex.Message);
    }

    [Fact]
    public async Task Validator_passes_with_in_memory_stores()
    {
        using var sp = Build();
        var validator = new PermissionKitStartupValidator<string>(sp.GetRequiredService<IServiceProviderIsService>());
        await validator.StartAsync(CancellationToken.None);
    }

    [Fact]
    public void Validator_is_registered_as_hosted_service_once()
    {
        var sc = new ServiceCollection();
        sc.AddPermissionKit<string>();
        sc.AddPermissionKit<string>();
        Assert.Single(sc, d => d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService));
    }

    private sealed class MarkerResourceStore : IResourceStore
    {
        public Task<PermissionResource?> FindByNameAsync(string name, CancellationToken ct = default) => Task.FromResult<PermissionResource?>(null);
        public Task<System.Collections.Generic.IReadOnlyList<PermissionResource>> ListAsync(string? search, int offset, int limit, CancellationToken ct = default) =>
            Task.FromResult<System.Collections.Generic.IReadOnlyList<PermissionResource>>(Array.Empty<PermissionResource>());
        public Task CreateAsync(PermissionResource resource, CancellationToken ct = default) => Task.CompletedTask;
        public Task UpdateAsync(PermissionResource resource, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteAsync(string name, CancellationToken ct = default) => Task.CompletedTask;
        public Task<System.Collections.Generic.IReadOnlyCollection<Permission>> FindPermissionsAsync(System.Collections.Generic.IEnumerable<Permission> permissions, CancellationToken ct = default) =>
            Task.FromResult<System.Collections.Generic.IReadOnlyCollection<Permission>>(Array.Empty<Permission>());
    }

    [Fact]
    public void Custom_store_replaces_the_earlier_registration()
    {
        using var sp = Build(b => b.AddResourceStore<MarkerResourceStore>());
        // Stores are wrapped so that direct writes flush the cache; the custom store is what sits inside.
        var store = sp.GetRequiredService<IResourceStore>();
        Assert.IsNotType<InMemoryResourceStore>(store);
        Assert.Equal("InvalidatingResourceStore", store.GetType().Name);
        Assert.Equal("InvalidatingRolePermissionStore", sp.GetRequiredService<IRolePermissionStore>().GetType().Name);
    }

    [Fact]
    public void Managers_and_evaluator_resolve()
    {
        using var sp = Build();
        Assert.IsType<ResourceManager<string>>(sp.GetRequiredService<IResourceManager>());
        Assert.IsType<RolePermissionManager<string>>(sp.GetRequiredService<IRolePermissionManager>());
        Assert.IsType<DefaultPolicyEvaluator<string>>(sp.GetRequiredService<IPolicyEvaluator<string>>());
        Assert.IsType<MemoryPolicyCache<string>>(sp.GetRequiredService<IPolicyCache<string>>());
        Assert.IsType<NoOpUnitOfWork>(sp.GetRequiredService<IPermissionKitUnitOfWork>());
    }

    [Fact]
    public void Options_are_configurable_and_distributed_cache_can_be_selected()
    {
        var sc = new ServiceCollection();
        sc.AddPermissionKit<Guid>(o => o.PermissionClaimType = "perm").AddDistributedCache();
        sc.AddDistributedMemoryCache();
        using var sp = sc.BuildServiceProvider();

        Assert.Equal("perm", sp.GetRequiredService<IOptions<PermissionKitOptions>>().Value.PermissionClaimType);
        Assert.IsType<DistributedPolicyCache<Guid>>(sp.GetRequiredService<IPolicyCache<Guid>>());
    }

    private static ClaimsPrincipal WithClaim(string type, string value) =>
        new(new ClaimsIdentity(new[] { new Claim(type, value) }, "test"));

    [Fact]
    public void Accessor_parses_int_guid_and_string_keys_and_falls_back_to_name_identifier()
    {
        var options = Options.Create(new PermissionKitOptions());
        var guid = Guid.NewGuid();

        Assert.True(new ClaimsUserKeyAccessor<int>(options).TryGetUserKey(WithClaim("sub", "42"), out var i));
        Assert.Equal(42, i);
        Assert.True(new ClaimsUserKeyAccessor<Guid>(options).TryGetUserKey(WithClaim(ClaimTypes.NameIdentifier, guid.ToString()), out var g));
        Assert.Equal(guid, g);
        Assert.True(new ClaimsUserKeyAccessor<string>(options).TryGetUserKey(WithClaim("sub", "abc"), out var s));
        Assert.Equal("abc", s);
    }

    [Fact]
    public void Accessor_rejects_missing_or_unparseable_claims()
    {
        var options = Options.Create(new PermissionKitOptions());
        Assert.False(new ClaimsUserKeyAccessor<int>(options).TryGetUserKey(WithClaim("sub", "abc"), out _));
        Assert.False(new ClaimsUserKeyAccessor<int>(options).TryGetUserKey(new ClaimsPrincipal(new ClaimsIdentity()), out _));
    }

    [Fact]
    public void Accessor_ignores_claims_of_unauthenticated_identities_and_reads_the_authenticated_one()
    {
        var options = Options.Create(new PermissionKitOptions());
        var unauthenticated = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("sub", "victim") }));
        Assert.False(new ClaimsUserKeyAccessor<string>(options).TryGetUserKey(unauthenticated, out _));

        var mixed = new ClaimsPrincipal(new[]
        {
            new ClaimsIdentity(new[] { new Claim("sub", "victim") }),
            new ClaimsIdentity(new[] { new Claim("sub", "real") }, "test"),
        });
        Assert.True(new ClaimsUserKeyAccessor<string>(options).TryGetUserKey(mixed, out var id));
        Assert.Equal("real", id);
    }

    [Fact]
    public void Custom_parser_is_used()
    {
        var sc = new ServiceCollection();
        sc.AddPermissionKit<int>().UseUserKeyParser((string v, out int id) => int.TryParse(v.Replace("user-", ""), out id));
        using var sp = sc.BuildServiceProvider();

        Assert.True(sp.GetRequiredService<IUserKeyAccessor<int>>().TryGetUserKey(WithClaim("sub", "user-7"), out var id));
        Assert.Equal(7, id);
    }
}
