using System.Security.Claims;
using Backend.Data;
using Backend.Models;
using Microsoft.EntityFrameworkCore;

namespace Backend.Services;

public static class UnitAccess
{
    // The database is the authority for role and organization membership.
    public static async Task<Account?> CurrentAccountAsync(AppDbContext db, ClaimsPrincipal user)
    {
        if (user.Identity?.IsAuthenticated != true ||
            !Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub"), out var id))
            return null;

        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id);
        // A seller's temporary-password token must not become a full-access
        // token when another session finishes the password change. Re-login.
        return account is not null && user.IsInRole(account.Role.ToString()) &&
            (account.Role != AccountRole.Salesperson || (!account.PasswordResetRequired &&
                user.FindFirstValue("passwordResetRequired") != "true")) ? account : null;
    }

    public static IQueryable<Unit> Scope(AppDbContext db, Account account)
    {
        if (account.Role == AccountRole.Admin)
            return db.Units;

        if (account.Role is (AccountRole.Dealer or AccountRole.Salesperson) &&
            account.DealerId is Guid dealerId && account.CustomerId is null)
        {
            var owned = db.Units.Where(u => u.DealerId == dealerId &&
                (u.CustomerId == null || db.Customers.Any(c => c.Id == u.CustomerId && c.DealerId == dealerId)));
            return account.Role == AccountRole.Salesperson
                ? owned.Where(u => u.SalespersonAccountId == account.Id)
                : owned;
        }

        if (account.Role == AccountRole.Customer && account.CustomerId is Guid customerId)
        {
            var dealers = db.Customers.Where(c => c.Id == customerId &&
                    (account.DealerId == null || c.DealerId == account.DealerId))
                .Select(c => (Guid?)c.DealerId);

            // Legacy account-only customer assignments remain visible to that
            // account, not to all other accounts in its customer organization.
            return db.Units.Where(u => u.DealerId != null && dealers.Contains(u.DealerId) &&
                (u.CustomerId == customerId || (u.CustomerId == null && u.AccountId == account.Id)));
        }

        // Unresolved/inventory units are accessible only to Admin.
        return db.Units.Where(_ => false);
    }

    public static bool IsValidMac(string mac) =>
        mac.Length == 12 && mac.All(Uri.IsHexDigit);

    // Inverse of Scope for live notification fan-out. Re-evaluated at publish
    // time instead of keeping per-unit group membership that can become stale.
    public static IQueryable<Account> MeasurementRecipients(AppDbContext db, Guid unitId) =>
        db.Accounts.Where(a => db.Units.Any(u => u.Id == unitId && (
            a.Role == AccountRole.Admin ||
            ((a.Role == AccountRole.Dealer || (a.Role == AccountRole.Salesperson &&
                !a.PasswordResetRequired && u.SalespersonAccountId == a.Id)) &&
                a.DealerId != null && a.CustomerId == null && u.DealerId == a.DealerId &&
                (u.CustomerId == null || db.Customers.Any(c => c.Id == u.CustomerId && c.DealerId == a.DealerId))) ||
            (a.Role == AccountRole.Customer && a.CustomerId != null && u.DealerId != null &&
                db.Customers.Any(c => c.Id == a.CustomerId && c.DealerId == u.DealerId &&
                    (a.DealerId == null || a.DealerId == c.DealerId)) &&
                (u.CustomerId == a.CustomerId || (u.CustomerId == null && u.AccountId == a.Id))))));
}
