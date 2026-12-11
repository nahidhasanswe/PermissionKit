using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using PermissionKit.Abstractions;
using Xunit;

namespace PermissionKit.Tests;

public class WrapOnceTests
{
    [Fact]
    public void Adding_store_invalidation_twice_wraps_each_store_once()
    {
        var sc = new ServiceCollection();
        sc.AddPermissionKit<string>().AddInMemoryStores();
        sc.AddStoreCacheInvalidation(typeof(string));
        sc.AddStoreCacheInvalidation(typeof(string));

        using var sp = sc.BuildServiceProvider();
        var store = sp.GetRequiredService<IResourceStore>();
        Assert.Equal("InvalidatingResourceStore", store.GetType().Name);
        Assert.Single(sc, d => d.ServiceType == typeof(IResourceStore) && !d.IsKeyedService);
        Assert.Single(sc, d => d.ServiceType == typeof(IResourceStore) && d.IsKeyedService);
    }
}
