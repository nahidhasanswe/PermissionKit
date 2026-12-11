# PermissionKit.DynamoDb.Tests

Runs the shared store conformance suite (`StoreConformanceTests`) plus DynamoDB-specific tests against DynamoDB Local. Not part
of `PermissionKit.sln`, because it needs a running emulator.

```sh
docker run -d --name pk-dynamodb -p 8002:8000 amazon/dynamodb-local
export PERMISSIONKIT_DYNAMODB=http://localhost:8002
dotnet test tests/PermissionKit.DynamoDb.Tests
docker rm -f pk-dynamodb
```

- `PERMISSIONKIT_DYNAMODB` is the endpoint URL. Without it the tests fail with a message saying so.
- Credentials are fake (`local`/`local`) and set in code; nothing real is needed or read.
- Every test creates its own tables under a unique random prefix (`pkt_<guid>_`) and deletes them afterwards.
