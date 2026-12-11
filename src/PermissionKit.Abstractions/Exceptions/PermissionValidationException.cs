using System;
using System.Collections.Generic;

namespace PermissionKit.Abstractions;

public sealed class PermissionValidationException : Exception
{
    public PermissionValidationException(string message, IReadOnlyCollection<Permission>? invalidPermissions = null)
        : base(message)
    {
        InvalidPermissions = invalidPermissions ?? Array.Empty<Permission>();
    }

    public IReadOnlyCollection<Permission> InvalidPermissions { get; }
}
