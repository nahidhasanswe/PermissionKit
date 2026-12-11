using System;
using System.ComponentModel;
using System.Linq;
using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Microsoft.Extensions.Options;
using PermissionKit.Abstractions;

namespace PermissionKit;

public delegate bool UserKeyParser<TUserKey>(string value, [MaybeNullWhen(false)] out TUserKey userId);

/// <summary>
/// Reads the user key from <see cref="PermissionKitOptions.UserIdClaimType"/> (falling back to
/// <see cref="PermissionKitOptions.UserIdFallbackClaimType"/>) and converts it with a <see cref="TypeConverter"/>
/// (string, int, long, Guid, ...) or a custom <see cref="UserKeyParser{TUserKey}"/>.
/// </summary>
public sealed class ClaimsUserKeyAccessor<TUserKey> : IUserKeyAccessor<TUserKey> where TUserKey : notnull
{
    private readonly PermissionKitOptions _options;
    private readonly UserKeyParser<TUserKey>? _parser;

    public ClaimsUserKeyAccessor(IOptions<PermissionKitOptions> options, UserKeyParser<TUserKey>? parser = null)
    {
        _options = options.Value;
        _parser = parser;
    }

    public bool TryGetUserKey(ClaimsPrincipal principal, [MaybeNullWhen(false)] out TUserKey userId)
    {
        userId = default;
        // Only authenticated identities count: an unauthenticated identity that merely carries a "sub" claim is anonymous.
        var identities = principal.Identities.Where(i => i.IsAuthenticated).ToList();
        var raw = FirstValue(identities, _options.UserIdClaimType) ?? FirstValue(identities, _options.UserIdFallbackClaimType);
        if (string.IsNullOrWhiteSpace(raw)) return false;

        if (_parser is not null) return _parser(raw, out userId);
        return TryConvert(raw, out userId);
    }

    private static string? FirstValue(System.Collections.Generic.IEnumerable<ClaimsIdentity> identities, string claimType) =>
        identities.Select(i => i.FindFirst(claimType)?.Value).FirstOrDefault(v => v is not null);

    private static bool TryConvert(string raw, [MaybeNullWhen(false)] out TUserKey userId)
    {
        userId = default;
        if (typeof(TUserKey) == typeof(string))
        {
            userId = (TUserKey)(object)raw;
            return true;
        }

        var converter = TypeDescriptor.GetConverter(typeof(TUserKey));
        if (!converter.CanConvertFrom(typeof(string))) return false;
        try
        {
            if (converter.ConvertFromInvariantString(raw) is TUserKey converted
                // Converters are lenient ("0x10", " 16", "+16" all become 16). Accept only the canonical text, so one
                // user cannot be reached through several different "sub" values.
                && string.Equals(converter.ConvertToInvariantString(converted), raw, StringComparison.OrdinalIgnoreCase))
            {
                userId = converted;
                return true;
            }
        }
        catch (Exception)
        {
            // TypeConverters wrap format errors in a plain Exception.
        }
        return false;
    }
}
