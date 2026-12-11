using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Xunit;

namespace PermissionKit.AspNetCore.Tests;

public class AuthorizationTests
{
    [Fact]
    public async Task Permission_via_default_user_and_role_is_allowed_and_missing_is_forbidden()
    {
        await using var app = await TestApp.StartAsync();

        // Default permission lets anonymous callers in.
        Assert.Equal(HttpStatusCode.OK, (await app.GetAsync("/orders")).StatusCode);
        // Anonymous without the permission is challenged (401); authenticated without it is forbidden (403).
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.GetAsync("/delete")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.GetAsync("/delete", user: "nobody")).StatusCode);
        // Granted directly to the user.
        Assert.Equal(HttpStatusCode.OK, (await app.GetAsync("/delete", user: "u1")).StatusCode);
        // Granted through a role claim.
        Assert.Equal(HttpStatusCode.OK, (await app.GetAsync("/admin", user: "u2", roles: "admin")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.GetAsync("/admin", user: "u2")).StatusCode);
    }

    [Fact]
    public async Task Any_of_semantics_within_one_attribute_and_all_of_across_attributes()
    {
        await using var app = await TestApp.StartAsync();

        // /orders accepts order:read.everyone OR order:all; u1 has neither directly but gets the default.
        Assert.Equal(HttpStatusCode.OK, (await app.GetAsync("/orders", user: "u1")).StatusCode);
        // /both needs order:delete AND policy:manage.
        Assert.Equal(HttpStatusCode.Forbidden, (await app.GetAsync("/both", user: "u1")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.GetAsync("/both", user: "u2", roles: "admin")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await app.GetAsync("/both", user: "u3", roles: "admin")).StatusCode);
    }

    [Fact]
    public async Task Endpoints_without_the_attribute_are_untouched()
    {
        await using var app = await TestApp.StartAsync();
        Assert.Equal(HttpStatusCode.OK, (await app.GetAsync("/open")).StatusCode);
    }

    [Fact]
    public async Task Claims_arriving_in_the_token_are_ignored_by_default_so_revocation_is_immediate()
    {
        await using var app = await TestApp.StartAsync();

        // "stranger" has no grants in the stores, only a token that says policy:manage / order:delete.
        Assert.Equal(HttpStatusCode.Forbidden, (await app.GetAsync("/admin", user: "stranger", perms: "policy:manage")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.GetAsync("/delete", user: "stranger", perms: "order:delete")).StatusCode);
        // ... and they do not even survive into the claims the app sees.
        var claims = (await (await app.GetAsync("/claims", user: "stranger", perms: "policy:manage")).Content.ReadFromJsonAsync<string[]>())!;
        Assert.Equal(new[] { "order:read.everyone" }, claims);
    }

    [Fact]
    public async Task Claims_arriving_in_the_token_are_honoured_when_explicitly_trusted()
    {
        await using var app = await TestApp.StartAsync(trustTokenClaims: true);
        Assert.Equal(HttpStatusCode.OK, (await app.GetAsync("/delete", user: "stranger", perms: "order:delete")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await app.GetAsync("/admin", user: "stranger", perms: "policy:manage")).StatusCode);
    }

    [Fact]
    public async Task Without_the_middleware_token_claims_are_ignored_by_default_too()
    {
        await using var app = await TestApp.StartAsync(middleware: false);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.GetAsync("/admin", user: "stranger", perms: "policy:manage")).StatusCode);
    }

    [Fact]
    public async Task A_misordered_middleware_does_not_lock_authenticated_users_out()
    {
        // UsePermissionKit() before UseAuthentication() stamps the anonymous principal; the handler must notice that the
        // user was replaced and evaluate the real one.
        await using var app = await TestApp.StartAsync(middlewareBeforeAuthentication: true);

        Assert.Equal(HttpStatusCode.OK, (await app.GetAsync("/delete", user: "u1")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.GetAsync("/delete", user: "nobody")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.GetAsync("/delete")).StatusCode);
    }

    [Fact]
    public async Task An_unauthenticated_identity_carrying_sub_gets_no_permissions()
    {
        await using var app = await TestApp.StartAsync();
        // The header handler only authenticates when X-User is present, so there is no way to send a "sub" that counts;
        // the accessor itself is covered in core tests. Here: anonymous stays anonymous, with only default permissions.
        var response = await app.GetAsync("/claims");
        Assert.Equal(new[] { "order:read.everyone" }, (await response.Content.ReadFromJsonAsync<string[]>())!);
    }

    [Fact]
    public async Task Authorization_works_without_the_middleware()
    {
        await using var app = await TestApp.StartAsync(middleware: false);

        Assert.Equal(HttpStatusCode.OK, (await app.GetAsync("/delete", user: "u1")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await app.GetAsync("/admin", user: "u2", roles: "admin")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.GetAsync("/admin", user: "u2")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await app.GetAsync("/orders")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.GetAsync("/delete")).StatusCode);
    }

    [Fact]
    public async Task Authorization_works_with_a_custom_claim_type()
    {
        await using var app = await TestApp.StartAsync(claimType: "perm");
        Assert.Equal(HttpStatusCode.OK, (await app.GetAsync("/delete", user: "u1")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.GetAsync("/delete", user: "nobody")).StatusCode);
    }
}

public class ClaimInjectionTests
{
    private static async Task<string[]> ClaimsOf(TestApp app, string? user = null, string? roles = null, string? perms = null) =>
        (await (await app.GetAsync("/claims", user, roles, perms)).Content.ReadFromJsonAsync<string[]>())!;

    [Fact]
    public async Task Middleware_adds_default_permissions_for_anonymous_callers()
    {
        await using var app = await TestApp.StartAsync();
        Assert.Equal(new[] { "order:read.everyone" }, await ClaimsOf(app));
    }

    [Fact]
    public async Task Middleware_adds_default_user_and_role_permissions_for_authenticated_callers()
    {
        await using var app = await TestApp.StartAsync();
        Assert.Equal(
            new[] { "order:delete", "order:read.everyone", "policy:manage" },
            await ClaimsOf(app, user: "u3", roles: "admin"));
    }

    [Fact]
    public async Task Existing_token_claims_are_not_duplicated()
    {
        await using var app = await TestApp.StartAsync();
        Assert.Equal(
            new[] { "order:delete", "order:read.everyone" },
            await ClaimsOf(app, user: "u1", perms: "ORDER:DELETE"));

        // When token claims are trusted they stay as they came, and are still not added twice.
        await using var trusting = await TestApp.StartAsync(trustTokenClaims: true);
        Assert.Equal(
            new[] { "ORDER:DELETE", "order:read.everyone" },
            await ClaimsOf(trusting, user: "u1", perms: "ORDER:DELETE"));
    }

    [Fact]
    public async Task Claim_type_is_configurable()
    {
        await using var app = await TestApp.StartAsync(claimType: "perm");
        Assert.Equal(new[] { "order:delete", "order:read.everyone" }, await ClaimsOf(app, user: "u1"));
    }

    [Fact]
    public async Task Claims_transformation_is_an_alternative_to_the_middleware()
    {
        await using var app = await TestApp.StartAsync(middleware: false, transformation: true);
        Assert.Equal(new[] { "order:delete", "order:read.everyone" }, await ClaimsOf(app, user: "u1"));
        // Claims transformation never runs for anonymous callers.
        Assert.Empty(await ClaimsOf(app));
    }

    [Fact]
    public async Task Running_both_middleware_and_transformation_adds_each_claim_once()
    {
        await using var app = await TestApp.StartAsync(transformation: true);
        Assert.Equal(new[] { "order:delete", "order:read.everyone" }, await ClaimsOf(app, user: "u1"));
    }
}

public class WildcardAuthorizationTests
{
    [Fact]
    public async Task Disabled_by_default_a_wildcard_grant_does_not_cover_other_permissions()
    {
        await using var app = await TestApp.StartAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await app.GetAsync("/delete", user: "u5")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.GetAsync("/delete", user: "x", perms: "order:all")).StatusCode);
    }

    [Fact]
    public async Task Enabled_a_stored_wildcard_grant_authorizes_and_expands_into_claims()
    {
        await using var app = await TestApp.StartAsync(wildcards: true);

        Assert.Equal(HttpStatusCode.OK, (await app.GetAsync("/delete", user: "u5")).StatusCode);
        var claims = (await (await app.GetAsync("/claims", user: "u5")).Content.ReadFromJsonAsync<string[]>())!;
        Assert.Equal(new[] { "order:all", "order:delete", "order:read.everyone" }, claims);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.GetAsync("/admin", user: "u5")).StatusCode);
    }

    [Fact]
    public async Task Enabled_a_wildcard_claim_in_the_token_authorizes_without_any_store_grant()
    {
        await using var app = await TestApp.StartAsync(wildcards: true, trustTokenClaims: true);

        Assert.Equal(HttpStatusCode.OK, (await app.GetAsync("/delete", user: "stranger", perms: "order:all")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.GetAsync("/admin", user: "stranger", perms: "order:all")).StatusCode);
    }

    [Fact]
    public async Task Enabled_without_the_middleware_still_authorizes()
    {
        await using var app = await TestApp.StartAsync(middleware: false, wildcards: true);
        Assert.Equal(HttpStatusCode.OK, (await app.GetAsync("/delete", user: "u5")).StatusCode);
    }
}
