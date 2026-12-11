using System.Collections.Generic;
using System.Linq;
using PermissionKit.Abstractions;

namespace PermissionKit;

/// <summary>What has to change to turn one permission set into another.</summary>
public sealed record PermissionChanges(IReadOnlyList<Permission> ToAdd, IReadOnlyList<Permission> ToRemove)
{
    public bool IsEmpty => ToAdd.Count == 0 && ToRemove.Count == 0;
}

/// <summary>The single place where "current vs desired permissions" is diffed. Stores and managers share it.</summary>
public static class PermissionDiff
{
    public static PermissionChanges Compute(IEnumerable<Permission> current, IEnumerable<Permission> desired)
    {
        var cur = new HashSet<Permission>(current);
        var des = new HashSet<Permission>(desired);
        return new PermissionChanges(
            des.Where(p => !cur.Contains(p)).ToList(),
            cur.Where(p => !des.Contains(p)).ToList());
    }
}
