using System;
using System.Linq;
using Microsoft.AspNetCore.Authorization;
using PermissionKit.Abstractions;

namespace PermissionKit.AspNetCore;

/// <summary>
/// Requires the caller to hold <b>at least one</b> of the listed permissions. Stack several attributes to require all of
/// them. Anonymous callers pass only if the default permissions satisfy it (otherwise they get a 401).
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
public sealed class HasPermissionAttribute : AuthorizeAttribute
{
    internal const string PolicyPrefix = "perm:";

    // Permissions cannot contain whitespace, so a space is an unambiguous separator.
    internal const char Separator = ' ';

    public HasPermissionAttribute(params string[] anyOf)
    {
        if (anyOf is null || anyOf.Length == 0)
            throw new ArgumentException("At least one permission is required.", nameof(anyOf));
        foreach (var value in anyOf)
            if (!Permission.TryParse(value, out _))
                throw new ArgumentException($"'{value}' is not a valid permission.", nameof(anyOf));

        Permissions = anyOf.Select(p => Permission.Parse(p).ToString()).ToArray();
        Policy = PolicyPrefix + string.Join(Separator, Permissions);
    }

    public string[] Permissions { get; }
}
