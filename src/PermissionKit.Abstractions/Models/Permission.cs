using System;
using System.Diagnostics.CodeAnalysis;

namespace PermissionKit.Abstractions;

/// <summary>
/// A permission in the form <c>resource:action</c> or <c>resource:action.scope</c>.
/// Comparison is case-insensitive; the original casing is preserved.
/// </summary>
public sealed class Permission : IEquatable<Permission>
{
    public const char ResourceSeparator = ':';
    public const char ScopeSeparator = '.';

    public Permission(string resource, string action, string? scope = null)
    {
        if (!TryValidate(resource, action, scope, out var error))
            throw new ArgumentException(error);

        Resource = resource;
        Action = action;
        Scope = scope;
    }

    public string Resource { get; }
    public string Action { get; }
    public string? Scope { get; }

    public static Permission Parse(string value)
    {
        if (!TryParse(value, out var permission))
            throw new FormatException($"'{value}' is not a valid permission. Expected 'resource:action' or 'resource:action.scope'.");
        return permission;
    }

    public static bool TryParse(string? value, [NotNullWhen(true)] out Permission? permission)
    {
        permission = null;
        if (string.IsNullOrWhiteSpace(value)) return false;

        var colon = value.IndexOf(ResourceSeparator);
        if (colon < 0) return false;

        var resource = value.Substring(0, colon);
        var rest = value.Substring(colon + 1);

        string action;
        string? scope = null;
        var dot = rest.IndexOf(ScopeSeparator);
        if (dot < 0)
        {
            action = rest;
        }
        else
        {
            action = rest.Substring(0, dot);
            scope = rest.Substring(dot + 1);
        }

        if (!TryValidate(resource, action, scope, out _)) return false;

        permission = new Permission(resource, action, scope);
        return true;
    }

    private static bool TryValidate(string? resource, string? action, string? scope, [NotNullWhen(false)] out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(resource) || resource.IndexOf(ResourceSeparator) >= 0 || HasWhitespace(resource))
            error = "Resource must be non-empty and must not contain ':' or whitespace.";
        else if (string.IsNullOrWhiteSpace(action) || action.IndexOfAny(new[] { ResourceSeparator, ScopeSeparator }) >= 0 || HasWhitespace(action))
            error = "Action must be non-empty and must not contain ':', '.' or whitespace.";
        else if (scope is not null && (scope.Length == 0 || scope.IndexOf(ResourceSeparator) >= 0 || HasWhitespace(scope)))
            error = "Scope, when present, must be non-empty and must not contain ':' or whitespace.";
        return error is null;
    }

    private static bool HasWhitespace(string s)
    {
        foreach (var c in s)
            if (char.IsWhiteSpace(c)) return true;
        return false;
    }

    public bool Equals(Permission? other) =>
        other is not null
        && string.Equals(Resource, other.Resource, StringComparison.OrdinalIgnoreCase)
        && string.Equals(Action, other.Action, StringComparison.OrdinalIgnoreCase)
        && string.Equals(Scope, other.Scope, StringComparison.OrdinalIgnoreCase);

    public override bool Equals(object? obj) => Equals(obj as Permission);

    public override int GetHashCode()
    {
        var h = new HashCode();
        h.Add(Resource, StringComparer.OrdinalIgnoreCase);
        h.Add(Action, StringComparer.OrdinalIgnoreCase);
        h.Add(Scope, StringComparer.OrdinalIgnoreCase);
        return h.ToHashCode();
    }

    public override string ToString() =>
        Scope is null ? $"{Resource}{ResourceSeparator}{Action}" : $"{Resource}{ResourceSeparator}{Action}{ScopeSeparator}{Scope}";

    public static bool operator ==(Permission? a, Permission? b) => a is null ? b is null : a.Equals(b);
    public static bool operator !=(Permission? a, Permission? b) => !(a == b);
    public static implicit operator string(Permission permission) => permission.ToString();
}
