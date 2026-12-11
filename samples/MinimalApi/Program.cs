using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using PermissionKit;
using PermissionKit.Abstractions;
using PermissionKit.AspNetCore;
using MongoDB.Driver;
using PermissionKit.EntityFrameworkCore;
using PermissionKit.MongoDb;

var builder = WebApplication.CreateBuilder(args);

// This sample "logs in" anyone who sends an X-User header and seeds an administrator called "admin", so it must never
// run anywhere real. `dotnet run` starts it in Development through Properties/launchSettings.json; any other
// environment (set ASPNETCORE_ENVIRONMENT) is refused.
if (!builder.Environment.IsDevelopment())
    throw new InvalidOperationException(
        "MinimalApi is a development sample with a header-based fake login. Run it with ASPNETCORE_ENVIRONMENT=Development.");

// 1. Authentication is the host's job. PermissionKit only reads the "sub" claim and role claims it produces.
builder.Services.AddAuthentication(DevAuthHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, DevAuthHandler>(DevAuthHandler.SchemeName, null);

// 2. Storage: PermissionKit's own context on SQLite. Hosts with an existing DbContext call
//    modelBuilder.ApplyPermissionKitConfiguration<string>() in OnModelCreating and pass that context type instead.
//    SQLite by default; Database:Provider=SqlServer or MongoDb (with ConnectionStrings:PermissionKit) switches provider.
var provider = builder.Configuration["Database:Provider"] ?? "Sqlite";
var connectionString = builder.Configuration.GetConnectionString("PermissionKit");
var kit = builder.Services.AddPermissionKit<string>();
if (provider == "MongoDb")
{
    var mongo = new MongoClient(connectionString ?? throw new InvalidOperationException("Set ConnectionStrings:PermissionKit."));
    kit.AddMongoStores(mongo.GetDatabase(builder.Configuration["Database:Name"] ?? "permissionkit_sample"),
        o => o.EnsureIndexesOnStartup = true);   // MongoDB has no migrations; this creates the indexes
}
else
{
    builder.Services.AddDbContext<PermissionKitDbContext<string>>(o =>
    {
        if (provider == "SqlServer")
            o.UseSqlServer(connectionString ?? throw new InvalidOperationException("Set ConnectionStrings:PermissionKit."),
                sql => sql.EnableRetryOnFailure());
        else
            o.UseSqlite(connectionString ?? "Data Source=permissionkit-sample.db");
    });
    kit.AddEntityFrameworkStores<PermissionKitDbContext<string>>();
}
kit.AddAspNetCore();

var app = builder.Build();

// Create the schema and seed on every start. Real apps use EF migrations, and seed once.
using (var scope = app.Services.CreateScope())
{
    var sp = scope.ServiceProvider;
    if (provider != "MongoDb")
        await sp.GetRequiredService<PermissionKitDbContext<string>>().Database.EnsureCreatedAsync();

    await sp.GetRequiredService<IResourceManager>().SyncAsync(new[]
    {
        new PermissionResource("order", new[]
        {
            Permission.Parse("order:read.everyone"), Permission.Parse("order:all"), Permission.Parse("order:delete"),
        }),
        new PermissionResource("policy", new[] { Permission.Parse("policy:manage") }),
    });
    // Everyone, signed in or not, may read orders.
    await sp.GetRequiredService<IDefaultPermissionManager>().SetAsync(new[] { Permission.Parse("order:read.everyone") });
    // A bootstrap administrator who can then grant permissions to others.
    await sp.GetRequiredService<IUserPermissionManager<string>>().SetAsync("admin", new[] { Permission.Parse("policy:manage") });
}

app.UseAuthentication();
app.UsePermissionKit();      // after authentication, before authorization
app.UseAuthorization();

// What the caller can do (the same claims your front end would read).
app.MapGet("/me", (ClaimsPrincipal user) => new
{
    user = user.FindFirstValue("sub"),
    permissions = user.GetPermissions().Select(p => p.ToString()).OrderBy(p => p),
});

// Any one of the listed permissions is enough.
app.MapGet("/orders", [HasPermission("order:read.everyone", "order:all")] () => new[] { "order-1", "order-2" });

app.MapDelete("/orders/{id}", [HasPermission("order:delete")] (string id) => Results.Ok($"deleted {id}"));

// Administration: grant permissions to a role or to a user. The managers reject permissions that do not exist.
app.MapPut("/admin/roles/{role}/permissions",
    [HasPermission("policy:manage")] async (string role, string[] permissions, IRolePermissionManager roles) =>
        await Grant(() => roles.SetAsync(role, permissions.Select(Permission.Parse))));

app.MapPut("/admin/users/{userId}/permissions",
    [HasPermission("policy:manage")] async (string userId, string[] permissions, IUserPermissionManager<string> users) =>
        await Grant(() => users.SetAsync(userId, permissions.Select(Permission.Parse))));

app.Run();

static async Task<IResult> Grant(Func<Task> grant)
{
    try
    {
        await grant();
        return Results.NoContent();
    }
    catch (Exception ex) when (ex is PermissionValidationException or FormatException)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
}
