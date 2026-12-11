# SQL Server tests

Runs the shared store contract (and a few SQL Server specific checks) against a real SQL Server. Not in the solution because it needs a server.

```sh
docker run -d --name pk-sqlserver-test -e ACCEPT_EULA=Y -e 'MSSQL_SA_PASSWORD=<strong password>' -p 14330:1433 mcr.microsoft.com/mssql/server:2022-latest
export PERMISSIONKIT_SQLSERVER='Server=localhost,14330;User Id=sa;Password=<strong password>;TrustServerCertificate=True'
dotnet test tests/PermissionKit.EntityFrameworkCore.SqlServer.Tests
```

Each test creates and drops its own database. Without the variable the tests fail with a clear message.
