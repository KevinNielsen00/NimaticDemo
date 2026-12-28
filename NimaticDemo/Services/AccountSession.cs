using System.Globalization;
using System.Security.Claims;
using Backend.Data;
using Backend.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Backend.Services;

public static class AccountSession
{
    public static bool Matches(Account account, ClaimsPrincipal user, bool allowPasswordReset = false) =>
        account.IsActive && user.Identity?.IsAuthenticated == true &&
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub"), out var id) &&
        id == account.Id && user.IsInRole(account.Role.ToString()) &&
        long.TryParse(user.FindFirstValue(TokenService.TokenVersionClaim), NumberStyles.None, CultureInfo.InvariantCulture, out var version) &&
        version > 0 && version == account.TokenVersion &&
        (allowPasswordReset || (!account.PasswordResetRequired && user.FindFirstValue("passwordResetRequired") != "true"));

    public static async Task<Account?> ResolveAsync(AppDbContext db, ClaimsPrincipal user,
        bool allowPasswordReset = false, CancellationToken cancellationToken = default)
    {
        if (user.Identity?.IsAuthenticated != true ||
            !Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub"), out var id)) return null;

        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, cancellationToken);
        return account is not null && Matches(account, user, allowPasswordReset) ? account : null;
    }
}

// Only the password-change action is allowed during a temporary-password session.
[AttributeUsage(AttributeTargets.Method)]
public sealed class AllowPasswordResetAttribute : Attribute;

// Run after authentication and before authorization for every protected HTTP endpoint.
// The signed token is not sufficient proof that the account is still eligible.
public sealed class AccountSessionMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, AppDbContext db)
    {
        var endpoint = context.GetEndpoint();
        if (context.User.Identity?.IsAuthenticated == true &&
            endpoint?.Metadata.GetMetadata<IAuthorizeData>() is not null &&
            endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null)
        {
            var allowReset = endpoint.Metadata.GetMetadata<AllowPasswordResetAttribute>() is not null;
            if (await AccountSession.ResolveAsync(db, context.User, allowReset, context.RequestAborted) is null)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.Headers.WWWAuthenticate = "Bearer";
                return;
            }
        }

        await next(context);
    }
}
