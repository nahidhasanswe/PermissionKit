using System;
using System.Collections.Generic;
using System.Linq;
using PermissionKit.Abstractions;

namespace PermissionKit;

internal static class ManagerGuards
{
    public static void RoleKey(string? roleKey)
    {
        if (string.IsNullOrWhiteSpace(roleKey))
            throw new PermissionValidationException("A role key is required.");
    }

    /// <summary>Copies the input so later changes by the caller cannot affect what is validated and stored.</summary>
    public static List<Permission> Permissions(IEnumerable<Permission>? permissions)
    {
        if (permissions is null) throw new ArgumentNullException(nameof(permissions));
        var list = permissions.ToList();
        if (list.Any(p => p is null)) throw new PermissionValidationException("Permissions must not contain null entries.");
        return list;
    }
}
