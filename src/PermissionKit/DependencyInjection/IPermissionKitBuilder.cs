using System;
using Microsoft.Extensions.DependencyInjection;

namespace PermissionKit;

/// <summary>
/// Non-generic view of <see cref="PermissionKitBuilder{TUserKey}"/>, so store packages can offer
/// <c>AddXxxStores&lt;TContext&gt;()</c> without making callers repeat the user-key type.
/// </summary>
public interface IPermissionKitBuilder
{
    IServiceCollection Services { get; }
    Type UserKeyType { get; }
}
