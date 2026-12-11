# PostgreSQL tests

Runs the shared store contract (plus PostgreSQL specific checks) against a real server. Not in the solution because it needs one.

```sh
export PERMISSIONKIT_POSTGRES='Host=localhost;Port=5432;Username=<user>;Password=<password>'
dotnet test tests/PermissionKit.EntityFrameworkCore.PostgreSql.Tests
```

Each test creates and drops its own `pk_<guid>` database, so the account needs CREATEDB; no other database is touched.
