using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text;
using Backend.Data;
using Backend.DTOs.Admin;
using Backend.Models;
using Microsoft.EntityFrameworkCore;

namespace Backend.Services;

public sealed record AccountManagementResult(int StatusCode, string? Message = null, object? Data = null);

public static class AccountManagementService
{
    private static bool IsManager(Account? actor) => actor?.Role == AccountRole.Admin ||
        (actor?.Role == AccountRole.Dealer && actor.DealerId.HasValue && actor.CustomerId == null);

    private static IQueryable<Account> Manageable(AppDbContext db, Account actor)
    {
        if (actor.Role == AccountRole.Admin) return db.Accounts;
        if (actor.Role != AccountRole.Dealer || actor.DealerId is not Guid dealerId || actor.CustomerId != null)
            return db.Accounts.Where(_ => false);
        return db.Accounts.Where(a =>
            (a.Role == AccountRole.Salesperson && a.DealerId == dealerId && a.CustomerId == null) ||
            (a.Role == AccountRole.Customer && a.CustomerId.HasValue &&
             (a.DealerId == null || a.DealerId == dealerId) &&
             db.Customers.Any(c => c.Id == a.CustomerId && c.DealerId == dealerId)));
    }

    public static bool ValidTemporaryPassword(string? password) => !string.IsNullOrWhiteSpace(password) &&
        password.Length >= 8 && Encoding.UTF8.GetByteCount(password) <= 72 && !password.Contains('\0') &&
        !PasswordPolicy.IsRetiredDefault(password);

    public static bool ValidIdentity(string? name, string? email) => !string.IsNullOrWhiteSpace(name) &&
        name.Trim().Length <= 150 && !name.Contains('\0') && !string.IsNullOrWhiteSpace(email) &&
        email.Trim().Length <= 254 && !email.Contains('\0') && new EmailAddressAttribute().IsValid(email.Trim());

    public static Task<AccountManagementResult> UpdateAsync(AppDbContext db, ClaimsPrincipal user, Guid id, UpdateAccountDto dto) =>
        MutateAsync(db, user, id, dto.ExpectedVersion, async (_, target) =>
        {
            if (!ValidIdentity(dto.Name, dto.Email)) return new(400, "A valid name and email are required.");
            var name = dto.Name.Trim();
            var email = dto.Email.Trim().ToLowerInvariant();
            if (await AccountCreationGuard.EmailExistsAsync(db, email, target.Id)) return new(409, "Email already exists.");
            if (target.Name == name && target.Email == email) return new(204);
            target.Name = name;
            target.Email = email;
            // Both are carried by JWTs. Re-login to avoid stale identity claims.
            target.TokenVersion = checked(target.TokenVersion + 1);
            return new(204);
        });

    public static Task<AccountManagementResult> SetStatusAsync(AppDbContext db, ClaimsPrincipal user, Guid id, SetAccountStatusDto dto) =>
        MutateAsync(db, user, id, dto.ExpectedVersion, async (actor, target) =>
        {
            if (dto.IsActive is not bool active) return new(400, "Account status is required.");
            if (!active && target.Id == actor.Id) return new(409, "You cannot deactivate your own account.");
            if (target.IsActive == active) return new(204);
            if (!active && target.Role == AccountRole.Admin && !await db.Accounts.AnyAsync(a =>
                a.Id != target.Id && a.Role == AccountRole.Admin && a.IsActive))
                return new(409, "The last active administrator cannot be deactivated.");
            target.IsActive = active;
            target.TokenVersion = checked(target.TokenVersion + 1);
            return new(204);
        });

    public static Task<AccountManagementResult> ResetPasswordAsync(AppDbContext db, ClaimsPrincipal user, Guid id, ResetAccountPasswordDto dto) =>
        MutateAsync(db, user, id, dto.ExpectedVersion, (_, target) =>
        {
            if (!ValidTemporaryPassword(dto.TempPassword)) return Task.FromResult(new AccountManagementResult(400, "A valid temporary password of 8 to 72 UTF-8 bytes is required."));
            target.PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.TempPassword);
            target.PasswordResetRequired = true;
            target.TokenVersion = checked(target.TokenVersion + 1);
            return Task.FromResult(new AccountManagementResult(204));
        });

    private static async Task<AccountManagementResult> MutateAsync(AppDbContext db, ClaimsPrincipal user, Guid id,
        long? expectedVersion, Func<Account, Account, Task<AccountManagementResult>> mutate)
    {
        if (expectedVersion is null or <= 0) return new(400, "Account version is required.");
        // Share the creation lock so concurrent edits cannot race email creation,
        // and two administrators cannot simultaneously deactivate one another.
        await using var transaction = await AccountCreationGuard.BeginAsync(db);
        var actor = await AccountSession.ResolveAsync(db, user);
        if (!IsManager(actor)) return new(403);
        var target = await Manageable(db, actor!).SingleOrDefaultAsync(a => a.Id == id);
        if (target is null) return new(404, "Account not found.");
        if (target.TokenVersion != expectedVersion.Value) return new(409, "Account changed. Refresh and retry.");
        var result = await mutate(actor!, target);
        if (result.StatusCode != 204) return result;
        try
        {
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        catch (DbUpdateConcurrencyException) { return new(409, "Account changed. Refresh and retry."); }
        return result;
    }

    public static async Task<AccountManagementResult> AssignedUnitsAsync(AppDbContext db, ClaimsPrincipal user, Guid id)
    {
        var actor = await AccountSession.ResolveAsync(db, user);
        if (!IsManager(actor)) return new(403);
        var target = await Manageable(db, actor!).AsNoTracking().SingleOrDefaultAsync(a => a.Id == id);
        if (target is null) return new(404, "Account not found.");
        // Admin's global privileges are not a personal device assignment.
        var units = target.Role == AccountRole.Admin ? db.Units.Where(u => u.AccountId == target.Id) :
            UnitAccess.OwnershipScope(db, target);
        var visible = UnitAccess.Scope(db, actor!);
        units = units.Where(u => visible.Any(v => v.Id == u.Id));
        return new(200, Data: await UnitOwnershipProjection.ReadAsync(units.OrderBy(u => u.UnitName).ThenBy(u => u.Id), actor!.Role));
    }
}
