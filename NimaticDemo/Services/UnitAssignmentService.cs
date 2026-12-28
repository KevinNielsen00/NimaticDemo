using Backend.Data;
using Backend.DTOs.Admin;
using Backend.DTOs.Units;
using Backend.Models;
using Microsoft.EntityFrameworkCore;

namespace Backend.Services;

public sealed record UnitAssignmentResult(int StatusCode, string? Message = null, UnitDto? Unit = null);

public static class UnitAssignmentService
{
    public static async Task<UnitAssignmentResult> AssignAsync(AppDbContext db, Account actor, AssignUnitDto dto)
    {
        if (actor.Role is not (AccountRole.Admin or AccountRole.Dealer or AccountRole.Salesperson))
            return new(403, "Assignment is not allowed.");

        var mac = dto.MacAddress?.Trim().ToUpperInvariant() ?? "";
        if (!UnitAccess.IsValidMac(mac))
            return new(400, "A 12-character hexadecimal MAC address is required.");

        // Resolve source ownership before looking at the destination account.
        var matches = await UnitAccess.Scope(db, actor).AsNoTracking()
            .Where(u => u.MacAddress.ToUpper() == mac).OrderBy(u => u.Id).Take(2).ToListAsync();
        if (matches.Count == 0)
            return new(404, "Unit not found.");
        if (matches.Count > 1)
            return new(409, "Unit identifier is ambiguous. Contact an administrator.");
        var unit = matches[0];

        var target = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == dto.AccountId);
        if (target is null || !target.IsActive)
            return new(404, "Target account not found.");

        Guid dealerId;
        Guid? customerId;
        if (target.Role == AccountRole.Dealer && actor.Role == AccountRole.Admin &&
            target.DealerId is Guid targetDealerId && target.CustomerId is null &&
            await db.Dealers.AnyAsync(d => d.Id == targetDealerId))
        {
            dealerId = targetDealerId;
            customerId = null;
        }
        else if (target.Role == AccountRole.Customer && target.CustomerId is Guid targetCustomerId)
        {
            var customer = await db.Customers.AsNoTracking().SingleOrDefaultAsync(c => c.Id == targetCustomerId);
            if (customer is null || (target.DealerId.HasValue && target.DealerId != customer.DealerId))
                return new(403, "Target account has no consistent customer organization.");

            dealerId = customer.DealerId;
            customerId = customer.Id;
            if (actor.Role != AccountRole.Admin && actor.DealerId != dealerId)
                return new(403, "Target customer is outside your dealer.");

            // Admin must allocate/transfer stock to a dealer before customer assignment.
            if (unit.DealerId != dealerId)
                return new(409, "Allocate the unit to the customer's dealer first.");
        }
        else
        {
            return new(403, "Target must be an eligible dealer or customer account.");
        }

        // A seller may never follow a device into a different dealer.
        var sellerId = unit.DealerId == dealerId ? unit.SalespersonAccountId : null;
        if (sellerId.HasValue && !await db.Accounts.AnyAsync(a =>
                a.Id == sellerId && a.Role == AccountRole.Salesperson && a.DealerId == dealerId && a.CustomerId == null))
            sellerId = null;

        if (unit.AccountId == target.Id && unit.CustomerId == customerId &&
            unit.DealerId == dealerId && unit.SalespersonAccountId == sellerId)
            return new(409, "Unit is already assigned to this account.");

        // A customer assignment always requires an explicit description; stock
        // allocations/returns clear the previous customer's description.
        string? tankContent = null;
        if (customerId.HasValue)
        {
            if (!TankContentRules.TryNormalize(dto.TankContent, out var normalized))
                return new(400, TankContentRules.ValidationMessage);
            tankContent = normalized;
        }

        var name = string.IsNullOrWhiteSpace(dto.UnitName) ? unit.UnitName : dto.UnitName.Trim();
        var location = string.IsNullOrWhiteSpace(dto.Location) ? unit.Location : dto.Location.Trim();

        // Compare both previous ownership and responsibility at write time.
        // A concurrent transfer/reassignment must not be overwritten by a stale request.
        var updated = await UnitAccess.Scope(db, actor)
            .Where(u => u.Id == unit.Id && u.DealerId == unit.DealerId &&
                u.CustomerId == unit.CustomerId && u.AccountId == unit.AccountId &&
                u.SalespersonAccountId == unit.SalespersonAccountId && u.TankContent == unit.TankContent &&
                db.Accounts.Any(a => a.Id == target.Id && a.IsActive && a.TokenVersion == target.TokenVersion))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(u => u.DealerId, (Guid?)dealerId)
                .SetProperty(u => u.CustomerId, customerId)
                .SetProperty(u => u.AccountId, (Guid?)target.Id)
                .SetProperty(u => u.SalespersonAccountId, sellerId)
                .SetProperty(u => u.UnitName, name)
                .SetProperty(u => u.Location, location)
                .SetProperty(u => u.TankContent, tankContent));

        if (updated != 1)
            return new(409, "Unit assignment changed. Refresh and retry.");

        var assigned = (await UnitOwnershipProjection.ReadAsync(
            UnitAccess.Scope(db, actor).Where(u => u.Id == unit.Id), actor.Role)).SingleOrDefault();
        return assigned is null ? new(409, "Unit assignment changed. Refresh and retry.") : new(200, Unit: assigned);
    }
}
