using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using PermissionKit.Abstractions;

namespace PermissionKit;

/// <summary>Per-process cache. Register as a singleton.</summary>
public sealed class MemoryPolicyCache<TUserKey> : IPolicyCache<TUserKey> where TUserKey : notnull
{
    private readonly IMemoryCache _cache;
    private readonly PermissionKitOptions _options;
    private CancellationTokenSource _generation = new();
    private long _version;

    public MemoryPolicyCache(IMemoryCache cache, IOptions<PermissionKitOptions> options)
    {
        _cache = cache;
        _options = options.Value;
    }

    private static string Key(TUserKey userId) => $"permissionkit:policy:{typeof(TUserKey).FullName}:{userId}";

    private string CurrentVersion() => Volatile.Read(ref _version).ToString(CultureInfo.InvariantCulture);

    public Task<string> GetVersionAsync(TUserKey userId, CancellationToken ct = default) => Task.FromResult(CurrentVersion());

    public Task<PolicyResult<TUserKey>?> GetAsync(TUserKey userId, string version, CancellationToken ct = default) =>
        Task.FromResult(_cache.TryGetValue(Key(userId), out PolicyResult<TUserKey>? policy) ? policy : null);

    public Task SetAsync(TUserKey userId, PolicyResult<TUserKey> policy, string version, CancellationToken ct = default)
    {
        if (_options.CacheDuration <= TimeSpan.Zero || version != CurrentVersion()) return Task.CompletedTask;

        var key = Key(userId);
        using (var entry = _cache.CreateEntry(key))
        {
            entry.Value = policy;
            entry.Size = 1; // keeps working when the host configured IMemoryCache.SizeLimit
            entry.AbsoluteExpirationRelativeToNow = _options.CacheDuration;
            entry.AddExpirationToken(new CancellationChangeToken(Volatile.Read(ref _generation).Token));
        }

        // An invalidation may have run between the check above and the write; if so, take the entry back out.
        if (version != CurrentVersion()) _cache.Remove(key);
        return Task.CompletedTask;
    }

    public Task InvalidateUserAsync(TUserKey userId, CancellationToken ct = default)
    {
        Interlocked.Increment(ref _version);
        _cache.Remove(Key(userId));
        return Task.CompletedTask;
    }

    public Task InvalidateAllAsync(CancellationToken ct = default)
    {
        Interlocked.Increment(ref _version);
        // Every entry carries the current generation's token; cancelling it expires them all.
        Interlocked.Exchange(ref _generation, new CancellationTokenSource()).Cancel();
        return Task.CompletedTask;
    }
}
