# PermissionKit.DynamoDb

Amazon DynamoDB stores for [PermissionKit](https://www.nuget.org/packages/PermissionKit), an identity-agnostic permission library for .NET: resources, role permissions, user permissions and default permissions, one item per aggregate, with optimistic concurrency through conditional writes.

```sh
dotnet add package PermissionKit.DynamoDb --prerelease
```

```
PermissionKit.Abstractions  ←  PermissionKit  ←  PermissionKit.DynamoDb  (+ AWSSDK.DynamoDBv2)
```

It replaces the in-memory stores and the unit of work of `PermissionKit` with DynamoDB ones. Add [`PermissionKit.AspNetCore`](https://www.nuget.org/packages/PermissionKit.AspNetCore) for the web integration.

## Quick start

```csharp
IAmazonDynamoDB client = new AmazonDynamoDBClient();   // yours: the container never disposes it

builder.Services.AddPermissionKit<string>()            // user key: string, int, long, Guid (stored as its invariant string)
    .AddDynamoDbStores(client, o =>
    {
        o.TablePrefix = "myapp_";                      // optional
        o.EnsureTablesOnStartup = true;                // creates the tables if missing
    })
    .AddAspNetCore();
```

## How it works

**Data model.** Four tables, each with one string hash key `Id`. Every aggregate (a resource, a role, a user, the default set) is **one item** with its permissions embedded, so every write is a single atomic item write. There are no secondary indexes (they are only eventually consistent). All reads are strongly consistent.

**A manager write.** You call a manager (for example `IUserPermissionManager<TUserKey>.SetAsync`). It runs inside `IPermissionKitUnitOfWork.ExecuteAsync`:

1. the manager validates the permissions (they must be declared on a resource), diffs them against the stored set and skips no-op writes,
2. the store reads the item, then writes it back conditionally (see below),
3. after the work finishes, the manager invalidates the policy cache precisely.

**Concurrency control: conditional writes plus retry.** Every item has a numeric version `Ver`. A new item is written with `attribute_not_exists` on `Id`; an existing one with `Ver = :v` (the version that was read), and `Ver` goes up by one. When the condition fails because somebody else wrote first, the store re-reads and tries again, up to 10 attempts with a short random pause, then throws `InvalidOperationException` ("kept changing").

**No transactions.** DynamoDB has no transaction that spans reads, so `IPermissionKitUnitOfWork` simply runs the work. Stores retry their own conflicts; if a `ConditionalCheckFailedException` still escapes the work (for example from your own code), the whole work is run again, up to 3 attempts. **Nothing is rolled back on failure.** Every store operation is atomic per item and idempotent, and cascades are ordered (grants are removed before the resource changes), so re-running finishes an interrupted one and a crash can never leave a grant of an undeclared permission. Keep work passed to the unit of work safe to repeat.

## Storage layout

On-demand (pay-per-request) tables, string hash key `Id`:

| Table | `Id` | Content |
|---|---|---|
| `pk_resources` | lower-cased resource name | `Name`, declared `Perms` (list), `Ver` |
| `pk_role_permissions` | role key (case-sensitive) | granted `Grants` (string set of lower-cased permissions), `Ver` |
| `pk_user_permissions` | user key (invariant string) | `Grants`, `Ver` |
| `pk_default_permissions` | `"default"` | `Grants`, `Ver` |

A role, user or default set with no permissions has no item (an empty set deletes it).

## Features

- Resource, role, user and default stores plus a unit of work, registered scoped.
- Conditional-write optimistic concurrency with automatic re-read and retry.
- **No index for "which permissions exist".** A permission `resource:action` is always declared by the resource named by its first segment (the managers enforce this and the resource store rejects anything else), so checking declared permissions on a grant is one `BatchGetItem` of the few resource items involved.
- **Cascade = scan.** Deleting a resource, or removing a permission from it, first removes the affected grants, then changes the resource. Finding the grants is a filtered, consistent scan of the role, user and default tables (50 keys per filter), then one optimistic read-modify-write per hit; an item left empty is deleted. The cost grows with the size of those tables, which is acceptable because resource changes are rare admin or deployment operations. Role and user reads and writes never scan (`ListRolesAsync` and resource `ListAsync` do).
- User keys of type `string`, `int`, `long` and `Guid`, or any type with a stable `ToString`.
- Table creation that waits until the tables are active, optionally on startup.
- Direct store writes flush the policy cache (see [Cache](#cache)).

## Configuration reference

`PermissionKitDynamoDbOptions`, set through `AddDynamoDbStores(client, o => ...)`:

| Option | Default | Meaning |
|---|---|---|
| `TablePrefix` | `""` | Prepended to every table name below (useful to share an account between environments). |
| `ResourcesTable` | `"pk_resources"` | Table of resources and their declared permissions. |
| `RolePermissionsTable` | `"pk_role_permissions"` | One item per role. |
| `UserPermissionsTable` | `"pk_user_permissions"` | One item per user. |
| `DefaultPermissionsTable` | `"pk_default_permissions"` | The single item of default permissions. |
| `MaxPermissionsPerItem` | `10000` | Most permissions one resource, role, user or the default set may hold. More is rejected with a `PermissionValidationException`; so is an item DynamoDB itself reports as too large. |
| `EnsureTablesOnStartup` | `false` | Creates the tables when the application starts (a hosted service). |

## Setup

DynamoDB has no migrations. Create the tables once, on startup or from a deployment step. It creates missing tables, waits until they are active (up to about a minute), and is safe to repeat.

```csharp
// on startup
.AddDynamoDbStores(client, o => o.EnsureTablesOnStartup = true)

// or as a deployment step (same options as at run time, so the names match)
var options = new PermissionKitDynamoDbOptions { TablePrefix = "myapp_" };
await PermissionKitDynamoDbInitializer.EnsureTablesAsync(new DynamoTables(client, Options.Create(options)));
```

Permissions: the table step needs `dynamodb:CreateTable` and `dynamodb:DescribeTable`. At run time the stores use `GetItem`, `BatchGetItem`, `PutItem`, `DeleteItem` and `Scan`. `PermissionKitDynamoDbInitializer.DeleteTablesAsync` removes the four tables (for tests and tear-down scripts).

`DynamoTables` holds the client and the resolved table names; it is registered as a singleton (the client itself is not registered, so the container cannot dispose it).

## Customization

- **Names and limits:** the options above. `MaxPermissionsPerItem` must stay below what fits in DynamoDB's 400 KB item limit (about 8 000 permissions of 40 characters), so lower it if your permission names are long. Chunking over several items was deliberately not done: it would give up single-item atomicity.
- **Mix with other stores:** the builder's typed methods replace single stores, for example `.AddResourceStore<MyStore>()` after `.AddDynamoDbStores(...)`.
- **Order of calls:** `AddDynamoDbStores` returns the non-generic `IPermissionKitBuilder`, so call typed builder methods first:

```csharp
builder.Services.AddPermissionKit<Guid>()
    .AddDistributedCache()                 // typed method: before the store package
    .AddDynamoDbStores(client)
    .AddAspNetCore();
```

- **User key type:** the key type you pass to `AddPermissionKit<TUserKey>` selects `DynamoUserPermissionStore<TUserKey>`, which stores the key as its invariant string. One key type per container.

## Cache

Writes made through the managers invalidate exactly the affected cache entries. Writes made directly to the registered stores (not through a manager) flush the **whole** policy cache, because `AddDynamoDbStores` wraps the stores. Writes that never go through them (the AWS console, another application) are not seen until the cache expires. See [Caching](https://github.com/nahidhasanswe/PermissionKit/blob/main/src/PermissionKit/README.md#caching).

## Limits and behavior to know

- **400 KB item limit.** One aggregate is one item, so it is capped at `MaxPermissionsPerItem` (default 10 000).
- **Granted permissions come back lower-cased** (resources keep their declared casing). Comparison is case-insensitive everywhere, so checks are unaffected.
- **Conflicts.** After 10 lost races on one item the write throws `InvalidOperationException`; retry the call.
- **No rollback.** A failure part-way through a multi-step write is not undone; re-running finishes it.
- **Cost of resource changes.** Deleting a resource or removing one of its permissions scans the grant tables.
- **Unknown permissions.** Granting a permission no resource declares fails (`PermissionValidationException` from the managers, `InvalidOperationException` if you call a store directly).
- **Lifetime.** Stores and the unit of work are scoped.

## Verification status

Verified with 27 tests (the shared store contract plus DynamoDB-specific tests) against **DynamoDB Local**; they need a running emulator (`tests/PermissionKit.DynamoDb.Tests`). **Not yet tried on real AWS**, so throughput, throttling and IAM setup are unverified.

## Related packages

- [`PermissionKit`](https://www.nuget.org/packages/PermissionKit): managers, evaluator, caching.
- [`PermissionKit.Abstractions`](https://www.nuget.org/packages/PermissionKit.Abstractions): the store contracts.
- [`PermissionKit.AspNetCore`](https://www.nuget.org/packages/PermissionKit.AspNetCore): `[HasPermission]` and the request pipeline.
- Other stores: [`PermissionKit.EntityFrameworkCore`](https://www.nuget.org/packages/PermissionKit.EntityFrameworkCore), [`PermissionKit.MongoDb`](https://www.nuget.org/packages/PermissionKit.MongoDb), [`PermissionKit.CosmosDb`](https://www.nuget.org/packages/PermissionKit.CosmosDb), [`PermissionKit.RavenDb`](https://www.nuget.org/packages/PermissionKit.RavenDb).
- Source and issues: [github.com/nahidhasanswe/PermissionKit](https://github.com/nahidhasanswe/PermissionKit).
