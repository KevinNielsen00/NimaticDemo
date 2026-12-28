using Backend.Models;
using Backend.Services;
using Microsoft.EntityFrameworkCore;

namespace Backend.Data;

public static class SeedData
{
    public static async Task InitializeAsync(AppDbContext db, IConfiguration configuration)
    {
        // Never recreate demo users or modify passwords on an existing database.
        // Serialize the one-time bootstrap with other account-creation paths.
        await using var transaction = await AccountCreationGuard.BeginAsync(db);
        if (await db.Accounts.AnyAsync())
        {
            await transaction.CommitAsync();
            return;
        }

        var email = configuration["BootstrapAdmin:Email"];
        var password = configuration["BootstrapAdmin:Password"];
        const string name = "Administrator";
        if (!AccountManagementService.ValidIdentity(name, email) ||
            !AccountManagementService.ValidTemporaryPassword(password) || password!.Length < 16 ||
            !Guid.TryParse(configuration["AdminAccountId"], out var adminId) || adminId == Guid.Empty)
            throw new InvalidOperationException("Empty account database: configure BootstrapAdmin:Email, a unique temporary BootstrapAdmin:Password of at least 16 characters (up to 72 UTF-8 bytes), and a non-empty AdminAccountId before first startup.");

        db.Accounts.Add(new Account
        {
            Id = adminId,
            Name = name,
            Email = email!.Trim().ToLowerInvariant(),
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(password),
            Role = AccountRole.Admin,
            PasswordResetRequired = true
        });
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }
}
