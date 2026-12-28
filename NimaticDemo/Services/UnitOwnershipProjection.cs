using Backend.DTOs.Units;
using Backend.Models;
using Microsoft.EntityFrameworkCore;

namespace Backend.Services;

public static class UnitOwnershipProjection
{
    // Callers must scope the query before invoking this projection. Fetch only
    // the fields needed for ownership display, in one database query.
    public static async Task<List<UnitDto>> ReadAsync(IQueryable<Unit> scopedUnits, AccountRole viewerRole)
    {
        var rows = await scopedUnits.AsNoTracking().Select(u => new
        {
            u.Id, u.MacAddress, u.UnitName, u.Location, u.TankContent, u.CreatedAt,
            u.AccountId, u.DealerId, u.CustomerId, u.SalespersonAccountId,
            DealerName = u.Dealer == null ? null : u.Dealer.Name,
            CustomerName = u.Customer == null ? null : u.Customer.Name,
            CustomerDealerId = u.Customer == null ? null : (Guid?)u.Customer.DealerId,
            AccountRole = u.Account == null ? null : (AccountRole?)u.Account.Role,
            AccountDealerId = u.Account == null ? null : u.Account.DealerId,
            AccountCustomerId = u.Account == null ? null : u.Account.CustomerId,
            AccountCustomerName = u.Account == null || u.Account.Customer == null ? null : u.Account.Customer.Name,
            AccountCustomerDealerId = u.Account == null || u.Account.Customer == null ? null : (Guid?)u.Account.Customer.DealerId,
            SellerName = u.SalespersonAccount == null ? null : u.SalespersonAccount.Name,
            SellerRole = u.SalespersonAccount == null ? null : (AccountRole?)u.SalespersonAccount.Role,
            SellerDealerId = u.SalespersonAccount == null ? null : u.SalespersonAccount.DealerId,
            SellerCustomerId = u.SalespersonAccount == null ? null : u.SalespersonAccount.CustomerId
        }).ToListAsync();

        return rows.Select(row =>
        {
            var adminLink = row.AccountRole == AccountRole.Admin && row.AccountDealerId == null && row.AccountCustomerId == null;
            var inventory = row.DealerId == null && row.CustomerId == null && row.SalespersonAccountId == null &&
                (row.AccountId == null || adminLink);
            var validDealer = row.DealerId.HasValue && row.DealerName != null;
            var directCustomer = validDealer && row.CustomerId.HasValue && row.CustomerDealerId == row.DealerId;
            // Legacy account-only assignments remain scoped to that account in
            // UnitAccess; showing its verified customer name does not broaden access.
            var legacyCustomer = validDealer && row.CustomerId == null && row.AccountRole == AccountRole.Customer &&
                row.AccountCustomerId.HasValue && row.AccountCustomerDealerId == row.DealerId &&
                (row.AccountDealerId == null || row.AccountDealerId == row.DealerId);
            var validSeller = validDealer && row.SalespersonAccountId.HasValue && row.SellerRole == AccountRole.Salesperson &&
                row.SellerDealerId == row.DealerId && row.SellerCustomerId == null;

            // Match the migration's compatible legacy links, but flag cross-tenant
            // conflicts rather than presenting them as confirmed allocations.
            var consistentAccount = row.AccountId == null ||
                (adminLink && directCustomer) ||
                (row.AccountRole == AccountRole.Dealer && row.AccountDealerId == row.DealerId &&
                    (row.AccountCustomerId == null || (directCustomer && row.AccountCustomerId == row.CustomerId))) ||
                (row.AccountRole == AccountRole.Customer && (legacyCustomer ||
                    (directCustomer && (row.AccountDealerId == null || row.AccountDealerId == row.DealerId) &&
                        (row.AccountCustomerId == row.CustomerId ||
                         (row.AccountCustomerId == null && row.AccountDealerId == row.DealerId)))));
            var consistent = validDealer && (row.CustomerId == null || directCustomer) && consistentAccount &&
                (row.SalespersonAccountId == null || validSeller);
            var status = inventory ? "InInventory" : !consistent ? "ReviewRequired" :
                directCustomer || legacyCustomer ? "CustomerAssigned" : "DealerStock";

            return new UnitDto
            {
                Id = row.Id, MacAddress = row.MacAddress, UnitName = row.UnitName,
                Location = row.Location, CreatedAt = row.CreatedAt,
                TankContent = viewerRole == AccountRole.Admin || status == "CustomerAssigned" ? row.TankContent : null,
                AccountId = viewerRole == AccountRole.Admin || inventory || (validDealer && consistentAccount) ? row.AccountId : null,
                DealerId = validDealer ? row.DealerId : null,
                CustomerId = viewerRole == AccountRole.Admin || directCustomer ? row.CustomerId : null,
                SalespersonAccountId = validSeller ? row.SalespersonAccountId : null,
                DealerName = validDealer ? row.DealerName : null,
                CustomerName = directCustomer ? row.CustomerName : legacyCustomer ? row.AccountCustomerName : null,
                SalespersonName = validSeller ? row.SellerName : null,
                OwnershipStatus = status
            };
        }).ToList();
    }
}
