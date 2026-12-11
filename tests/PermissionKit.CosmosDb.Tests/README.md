# Cosmos DB tests

Runs the shared store contract and Cosmos specific checks against a Cosmos DB account or the Linux emulator. Set `PERMISSIONKIT_COSMOSDB` to a connection string.

```sh
# vNext (preview) emulator, gateway mode over http on 8081 (amd64 image: runs under emulation on Apple Silicon)
docker run -d --name pk-cosmos --platform linux/amd64 -p 8081:8081 -p 10250-10255:10250-10255 \
  mcr.microsoft.com/cosmosdb/linux/azure-cosmos-emulator:vnext-preview

# the emulator's well-known public key is in Microsoft's emulator documentation
export PERMISSIONKIT_COSMOSDB='AccountEndpoint=http://localhost:8081/;AccountKey=<emulator key>'
dotnet test tests/PermissionKit.CosmosDb.Tests
```

The tests create the client in gateway mode with `LimitToEndpoint = true`. Each test creates its own `pk_<guid>` database and deletes it afterwards. Against a real account every test creates a container, so use a serverless or low-throughput account (the container is created with the account default throughput).
