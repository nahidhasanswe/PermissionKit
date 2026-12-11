namespace PermissionKit.Abstractions;

/// <summary>
/// Optional "wildcard" permissions. Off by default, so permissions match exactly.
/// <para>
/// When <see cref="Enabled"/> (with the default wildcard <c>all</c>):
/// <list type="bullet">
/// <item><c>order:all</c> covers every permission of <c>order</c>, with any action and any scope.</item>
/// <item><c>order:all.everyone</c> covers every action of <c>order</c> with the scope <c>everyone</c>.</item>
/// <item><c>order:read.all</c> covers <c>order:read</c> with any scope (<c>order:read.everyone</c>, <c>order:read.own</c>, ...),
/// but not the unscoped <c>order:read</c>.</item>
/// </list>
/// Wildcards never cross resources.
/// </para>
/// </summary>
public sealed class ScopeWildcardOptions
{
    /// <summary>Turns wildcard matching on. Default false.</summary>
    public bool Enabled { get; set; }

    /// <summary>An action with this name covers every action of its resource. Null or empty turns this rule off.</summary>
    public string? ActionWildcard { get; set; } = "all";

    /// <summary>A scope with this name covers every scope. Null or empty turns this rule off.</summary>
    public string? ScopeWildcard { get; set; } = "all";
}
