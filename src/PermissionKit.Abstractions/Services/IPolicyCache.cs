using System.Threading;
using System.Threading.Tasks;

namespace PermissionKit.Abstractions;

/// <summary>
/// Caches evaluated policies. Callers capture <see cref="GetVersionAsync"/> <b>before</b> loading a policy and pass it to
/// <see cref="GetAsync"/> and <see cref="SetAsync"/>. If an invalidation happened in between, the write is discarded,
/// so a policy built from data that has since been revoked is never served.
/// </summary>
public interface IPolicyCache<TUserKey>
{
    /// <summary>An opaque token describing the cache's current invalidation state for this user.</summary>
    Task<string> GetVersionAsync(TUserKey userId, CancellationToken ct = default);
    Task<PolicyResult<TUserKey>?> GetAsync(TUserKey userId, string version, CancellationToken ct = default);
    Task SetAsync(TUserKey userId, PolicyResult<TUserKey> policy, string version, CancellationToken ct = default);
    Task InvalidateUserAsync(TUserKey userId, CancellationToken ct = default);
    Task InvalidateAllAsync(CancellationToken ct = default);
}
