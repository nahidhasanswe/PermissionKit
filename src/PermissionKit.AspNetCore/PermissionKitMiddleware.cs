using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using PermissionKit.Abstractions;

namespace PermissionKit.AspNetCore;

/// <summary>
/// Evaluates the caller's permissions once per request and adds them to the principal as claims. Place it after
/// <c>UseAuthentication()</c> and before <c>UseAuthorization()</c>. Anonymous callers receive the default permissions.
/// </summary>
public sealed class PermissionKitMiddleware
{
    /// <summary>
    /// Set in <see cref="HttpContext.Items"/> to the principal that carries the evaluated permission claims. It only counts
    /// while <see cref="HttpContext.User"/> is still that same instance, so replacing the user (a later authentication
    /// middleware, a per-endpoint authentication scheme) makes the handler evaluate the new user itself.
    /// </summary>
    public const string ProcessedKey = "PermissionKit.Processed";

    private readonly RequestDelegate _next;

    public PermissionKitMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context, IPrincipalPermissionEvaluator evaluator, IOptions<PermissionKitOptions> options)
    {
        var principal = context.User;
        if (!(context.Items.TryGetValue(ProcessedKey, out var done) && ReferenceEquals(done, principal)))
        {
            var permissions = await evaluator.EvaluateAsync(principal, context.RequestAborted);
            // The stores are the source of truth: claims the caller arrived with are replaced unless explicitly trusted.
            if (!options.Value.TrustTokenPermissionClaims)
                PermissionClaims.RemoveAll(principal, options.Value.PermissionClaimType);
            PermissionClaims.AddMissing(principal, permissions, options.Value.PermissionClaimType);
            context.Items[ProcessedKey] = principal;
        }
        await _next(context);
    }
}
