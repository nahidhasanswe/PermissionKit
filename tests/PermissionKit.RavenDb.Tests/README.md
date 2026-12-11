# RavenDB tests

Runs the shared store contract and RavenDB specific checks (concurrent writers, cascade, rollback of a failed unit of work, large role, case-insensitivity, builder wiring) against a RavenDB 7.2+ server.

```sh
docker run -d --name pk-ravendb -p 8090:8080 \
  -e RAVEN_Setup_Mode=None -e RAVEN_License_Eula_Accepted=true \
  -e RAVEN_Security_UnsecuredAccessAllowed=PrivateNetwork ravendb/ravendb:latest

export PERMISSIONKIT_RAVENDB='http://localhost:8090'
dotnet test tests/PermissionKit.RavenDb.Tests
```

Unsecured mode is for this local test only. The free community license is enough. Each test creates and hard-deletes its own `pk_<guid>` database. Remove the container with `docker rm -f pk-ravendb`.
