using System;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using PermissionKit.MongoDb.Documents;

namespace PermissionKit.MongoDb;

internal static class MongoMappings
{
    private static readonly object Gate = new();

    /// <summary>
    /// The driver refuses to write a Guid without a representation. Set it for this document type only (standard UUID),
    /// so nothing global changes for the host application.
    /// </summary>
    public static void EnsureRegistered<TUserKey>()
    {
        if (typeof(TUserKey) != typeof(Guid)) return;
        lock (Gate)
        {
            if (BsonClassMap.IsClassMapRegistered(typeof(GrantDoc<Guid>))) return;
            BsonClassMap.RegisterClassMap<GrantDoc<Guid>>(cm =>
            {
                cm.AutoMap();
                cm.MapIdMember(d => d.Id).SetSerializer(new GuidSerializer(GuidRepresentation.Standard));
            });
        }
    }
}
