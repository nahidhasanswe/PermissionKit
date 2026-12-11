using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;

namespace PermissionKit.Abstractions;

public interface IUserKeyAccessor<TUserKey>
{
    /// <summary>Extracts and parses the user key; false for anonymous principals or unparseable claims.</summary>
    bool TryGetUserKey(ClaimsPrincipal principal, [MaybeNullWhen(false)] out TUserKey userId);
}
