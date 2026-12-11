using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Raven.Client.Documents.Indexes;
using System.Linq;

namespace PermissionKit.RavenDb.Documents;

/// <summary>
/// A resource (collection <c>PkResources</c>, id <c>pkresources/{escaped lower-cased name}</c>), so a duplicate in any casing
/// hits the same document id.
/// </summary>
internal sealed class PkResource
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    /// <summary>Declared permissions in their declared casing.</summary>
    public List<string> Permissions { get; set; } = new();
}

/// <summary>
/// Grants of one role, user or the default set (collection <c>PkGrants</c>), as lower-cased permission strings.
/// Ids: <c>pkgrants/role/{escaped key}</c>, <c>pkgrants/user/{escaped key}</c>, <c>pkgrants/default</c>.
/// </summary>
internal sealed class PkGrant
{
    public string Id { get; set; } = string.Empty;
    /// <summary>The real role or user key (RavenDB ids are case-insensitive, the key is not).</summary>
    public string Key { get; set; } = string.Empty;
    public List<string> Keys { get; set; } = new();
}

/// <summary>Document ids. RavenDB compares ids case-insensitively, so anything that must be case-sensitive is escaped.</summary>
internal static class Ids
{
    public const string ResourcePrefix = "pkresources/";
    public const string RolePrefix = "pkgrants/role/";
    public const string UserPrefix = "pkgrants/user/";
    public const string Default = "pkgrants/default";

    public static string Resource(string name) => ResourcePrefix + Escape(name.ToLowerInvariant());
    public static string Role(string roleKey) => RolePrefix + Escape(roleKey);
    public static string User(string userKey) => UserPrefix + Escape(userKey);

    /// <summary>Keeps [a-z0-9-_.] and percent-encodes every other UTF-8 byte (so "Admin" and "admin" get different ids).</summary>
    public static string Escape(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            var c = (char)b;
            if (b < 128 && (c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_' or '.')) sb.Append(c);
            else sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }
}

/// <summary>
/// Static index over the permission keys of every grant document. Used only by the cascade (deleting a resource or removing
/// a permission from it), always with <c>WaitForNonStaleResults</c> so a grant written just before is found.
/// </summary>
internal sealed class PkGrants_ByKeys : AbstractIndexCreationTask<PkGrant>
{
    public PkGrants_ByKeys()
    {
        Map = grants => from g in grants select new { g.Keys };
    }
}
