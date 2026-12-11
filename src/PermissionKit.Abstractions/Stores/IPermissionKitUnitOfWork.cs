using System;
using System.Threading;
using System.Threading.Tasks;

namespace PermissionKit.Abstractions;

/// <summary>Lets managers run multi-step store writes atomically. Stores that cannot may no-op.</summary>
public interface IPermissionKitUnitOfWork
{
    Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default);
}
