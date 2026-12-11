using PermissionKit.Abstractions;
using PermissionKit.InMemory;

namespace PermissionKit.Tests;

public class InMemoryStoreTests : StoreConformanceTests
{
    private readonly InMemoryStoreData _data = new();

    public InMemoryStoreTests()
    {
        Resources = new InMemoryResourceStore(_data);
        Roles = new InMemoryRolePermissionStore(_data);
        Users = new InMemoryUserPermissionStore<string>(_data);
        Defaults = new InMemoryDefaultPermissionStore(_data);
    }

    protected override IResourceStore Resources { get; }
    protected override IRolePermissionStore Roles { get; }
    protected override IUserPermissionStore<string> Users { get; }
    protected override IDefaultPermissionStore Defaults { get; }
    protected override IPermissionKitUnitOfWork UnitOfWork { get; } = new NoOpUnitOfWork();
}
