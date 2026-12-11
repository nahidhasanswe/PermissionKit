using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Options;
using PermissionKit.Abstractions;

namespace PermissionKit;

/// <summary>
/// Shared cache over <see cref="IDistributedCache"/>.
/// <list type="bullet">
/// <item>Invalidating everything changes a global <b>generation</b> that is part of every key, so older entries are never
/// read again. A generation that is missing (first use, or evicted by the cache server) starts a new one, which fails
/// closed.</item>
/// <item>Invalidating one user deletes that user's entry <b>and</b> writes a fresh per-user <b>token</b>. Each entry records
/// the token that was current when its request began; a request that began before the invalidation but finishes after it
/// carries the old token, so its late write is recognised and ignored. Because the delete already removed every older
/// entry, losing the token key to cache eviction cannot bring a stale entry back; it only loosens that
/// in-flight-request check for the seconds a request takes.</item>
/// </list>
/// </summary>
public sealed class DistributedPolicyCache<TUserKey> : IPolicyCache<TUserKey> where TUserKey : notnull
{
    private readonly IDistributedCache _cache;
    private readonly PermissionKitOptions _options;
    private static readonly string Prefix = $"permissionkit:{typeof(TUserKey).FullName}";
    private static readonly string GenerationKey = $"{Prefix}:generation";

    public DistributedPolicyCache(IDistributedCache cache, IOptions<PermissionKitOptions> options)
    {
        _cache = cache;
        _options = options.Value;
    }

    private static string UserTokenKey(TUserKey userId) => $"{Prefix}:user:{userId}";
    private static string EntryKey(string generation, TUserKey userId) => $"{Prefix}:policy:{generation}:{userId}";

    public async Task<string> GetVersionAsync(TUserKey userId, CancellationToken ct = default)
    {
        var generation = await _cache.GetStringAsync(GenerationKey, ct).ConfigureAwait(false);
        if (generation is null)
        {
            generation = NewToken();
            await _cache.SetStringAsync(GenerationKey, generation, ct).ConfigureAwait(false);
        }
        var user = await _cache.GetStringAsync(UserTokenKey(userId), ct).ConfigureAwait(false) ?? string.Empty;
        return $"{generation}.{user}";
    }

    public async Task<PolicyResult<TUserKey>?> GetAsync(TUserKey userId, string version, CancellationToken ct = default)
    {
        var (generation, userToken) = Split(version);
        var bytes = await _cache.GetAsync(EntryKey(generation, userId), ct).ConfigureAwait(false);
        if (bytes is null) return null;

        try
        {
            var dto = JsonSerializer.Deserialize<Dto>(bytes);
            if (dto?.Roles is null || dto.Permissions is null || dto.UserToken != userToken) return null;

            var permissions = dto.Permissions
                .Select(p => Permission.TryParse(p, out var parsed) ? parsed : null)
                .OfType<Permission>().ToList();
            return new PolicyResult<TUserKey>(dto.UserId, dto.Roles, permissions);
        }
        catch (JsonException)
        {
            return null; // a corrupt or old-format entry is just a miss
        }
    }

    public async Task SetAsync(TUserKey userId, PolicyResult<TUserKey> policy, string version, CancellationToken ct = default)
    {
        if (_options.CacheDuration <= TimeSpan.Zero) return;

        var (generation, userToken) = Split(version);
        var dto = new Dto
        {
            UserToken = userToken,
            UserId = policy.UserId,
            Roles = policy.Roles.ToArray(),
            Permissions = policy.Permissions.Select(p => p.ToString()).ToArray(),
        };
        await _cache.SetAsync(
            EntryKey(generation, userId),
            JsonSerializer.SerializeToUtf8Bytes(dto),
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = _options.CacheDuration },
            ct).ConfigureAwait(false);
    }

    public async Task InvalidateUserAsync(TUserKey userId, CancellationToken ct = default)
    {
        // Token first, so that anything written from now on by an older request is recognisable; then delete the entry.
        // The token only has to outlive requests that are in flight right now.
        await _cache.SetStringAsync(
            UserTokenKey(userId), NewToken(),
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromTicks(Math.Max(_options.CacheDuration.Ticks, TimeSpan.TicksPerMinute) * 2) },
            ct).ConfigureAwait(false);

        var generation = await _cache.GetStringAsync(GenerationKey, ct).ConfigureAwait(false);
        if (generation is not null) await _cache.RemoveAsync(EntryKey(generation, userId), ct).ConfigureAwait(false);
    }

    public Task InvalidateAllAsync(CancellationToken ct = default) =>
        _cache.SetStringAsync(GenerationKey, NewToken(), ct);

    private static (string Generation, string UserToken) Split(string version)
    {
        var dot = version.IndexOf('.');
        return dot < 0 ? (version, string.Empty) : (version.Substring(0, dot), version.Substring(dot + 1));
    }

    private static string NewToken() => Guid.NewGuid().ToString("N");

    private sealed class Dto
    {
        public string UserToken { get; set; } = string.Empty;
        public TUserKey? UserId { get; set; }
        public string[] Roles { get; set; } = Array.Empty<string>();
        public string[] Permissions { get; set; } = Array.Empty<string>();
    }
}
