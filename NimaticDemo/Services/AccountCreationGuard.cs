using Backend.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Backend.Services;

// Serialize account creation and administration across all API roles so concurrent
// requests cannot both pass email availability or last-active-admin checks. A database unique constraint
// still belongs in a separate migration after reviewing legacy duplicates.
public static class AccountCreationGuard
{
    public static async Task<IDbContextTransaction> BeginAsync(AppDbContext db)
    {
        var transaction = await db.Database.BeginTransactionAsync();
        try
        {
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(727110183)");
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    public static Task<bool> EmailExistsAsync(AppDbContext db, string email, Guid? exceptId = null) =>
        db.Accounts.AnyAsync(a => a.Email.ToLower() == email && (!exceptId.HasValue || a.Id != exceptId.Value));
}
