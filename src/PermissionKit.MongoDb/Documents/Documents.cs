using System.Collections.Generic;
using MongoDB.Bson.Serialization.Attributes;

namespace PermissionKit.MongoDb.Documents;

/// <summary>A resource. <c>_id</c> is the lower-cased name, so a duplicate (in any casing) hits the primary key.</summary>
internal sealed class ResourceDoc
{
    [BsonId] public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    /// <summary>Declared permissions in their declared casing.</summary>
    public List<string> Permissions { get; set; } = new();
    /// <summary>The same permissions lower-cased, for lookups and for removing grants.</summary>
    public List<string> Keys { get; set; } = new();
    public long Version { get; set; }
}

/// <summary>Grants of one role, user or the default set, as lower-cased permission strings.</summary>
internal sealed class GrantDoc<TId>
{
    [BsonId] public TId Id { get; set; } = default!;
    public List<string> Keys { get; set; } = new();
    public long Version { get; set; }
}
