# MongoDB tests

Run the shared store contract and MongoDB specific checks on two servers: a **replica set** (transactions available) and a **standalone** server (no transactions).

```sh
docker run -d --name pk-mongo-rs -p 27018:27017 mongo:7 --replSet rs0 --bind_ip_all
docker exec pk-mongo-rs mongosh --quiet --eval 'rs.initiate({_id:"rs0",members:[{_id:0,host:"localhost:27017"}]})'
docker run -d --name pk-mongo-standalone -p 27019:27017 mongo:7

export PERMISSIONKIT_MONGODB='mongodb://localhost:27018/?directConnection=true'
export PERMISSIONKIT_MONGODB_STANDALONE='mongodb://localhost:27019'
dotnet test tests/PermissionKit.MongoDb.Tests
```

Each test creates and drops its own `pk_<guid>` database.
