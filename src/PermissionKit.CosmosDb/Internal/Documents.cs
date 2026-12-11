using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace PermissionKit.CosmosDb;

// Serialized with System.Text.Json by PermissionKit itself (through the stream APIs), so the result does not depend on
// the serializer the host configured on its CosmosClient.

internal static class DocTypes
{
    public const string Resource = "resource";
    public const string Role = "role";
    public const string User = "user";
    public const string Default = "default";
}

internal sealed class ResourceDoc
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("pk")] public string Pk { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = DocTypes.Resource;
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("nameKey")] public string NameKey { get; set; } = "";
    [JsonPropertyName("permissions")] public List<string> Permissions { get; set; } = new();
    [JsonPropertyName("keys")] public List<string> Keys { get; set; } = new();
    [JsonPropertyName("_etag"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ETag { get; set; }
}

internal sealed class GrantDoc
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("pk")] public string Pk { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "";
    /// <summary>The role key (roles only), kept so listing does not have to parse the partition key.</summary>
    [JsonPropertyName("key"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Key { get; set; }
    [JsonPropertyName("keys")] public List<string> Keys { get; set; } = new();
    [JsonPropertyName("_etag"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ETag { get; set; }
}
