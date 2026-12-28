using Backend.Data;
using Backend.DTOs.Admin;
using Backend.DTOs.Units;
using Backend.Models;
using Backend.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Backend.Controllers;

[ApiController]
[Route("api/dealer")]
[Authorize(Roles = "Dealer")]
public class DealerController : ControllerBase
{
    private readonly AppDbContext _db;

    public DealerController(AppDbContext db)
    {
        _db = db;
    }

    private async Task<Guid?> GetDealerIdAsync()
    {
        var actor = await UnitAccess.CurrentAccountAsync(_db, User);
        return actor?.Role == AccountRole.Dealer && actor.CustomerId is null ? actor.DealerId : null;
    }
    [HttpPost("customers")]
    public async Task<IActionResult> CreateCustomer([FromBody] CreateCustomerDto dto)
    {
        var dealerId = await GetDealerIdAsync();
        if (dealerId == null) return Forbid();

        var customer = new Customer { Name = dto.Name, DealerId = dealerId.Value };
        _db.Customers.Add(customer);
        await _db.SaveChangesAsync();
        return Ok(new { customer.Id, customer.Name, customer.DealerId });
    }

    [HttpGet("customers")]
    public async Task<IActionResult> GetCustomers()
    {
        var dealerId = await GetDealerIdAsync();
        if (dealerId == null) return Forbid();

        var customers = await _db.Customers
            .Where(c => c.DealerId == dealerId.Value)
            .Select(c => new { c.Id, c.Name, c.DealerId })
            .ToListAsync();

        return Ok(customers);
    }

    [HttpPost("accounts")]
    public async Task<IActionResult> CreateCustomerAccount([FromBody] CreateAccountDto dto)
    {
        var dealerId = await GetDealerIdAsync();
        if (dealerId == null) return Forbid();

        if (!AccountManagementService.ValidIdentity(dto.Name, dto.Email) || !AccountManagementService.ValidTemporaryPassword(dto.TempPassword))
            return BadRequest("A valid name, email and temporary password are required.");
        var email = dto.Email.Trim().ToLowerInvariant();
        await using var transaction = await AccountCreationGuard.BeginAsync(_db);
        if (await GetDealerIdAsync() != dealerId) return Forbid();
        if (await AccountCreationGuard.EmailExistsAsync(_db, email))
            return BadRequest("Email already exists.");

        if (dto.Role != AccountRole.Customer)
            return BadRequest("Only customer accounts may be created here.");

        if (dto.CustomerId is not Guid requestedCustomer)
            return BadRequest("A valid customer in this dealer is required.");
        var customer = await _db.Customers.FindAsync(requestedCustomer);
        if (customer is null || customer.DealerId != dealerId.Value)
            return BadRequest("A valid customer in this dealer is required.");
        var account = new Account
        {
            Name = dto.Name.Trim(),
            Email = email,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.TempPassword),
            Role = AccountRole.Customer,
            DealerId = dealerId,
            CustomerId = dto.CustomerId,
            PasswordResetRequired = true
        };

        _db.Accounts.Add(account);
        await _db.SaveChangesAsync();
        await transaction.CommitAsync();
        return Ok(new { account.Id, account.Email, Role = account.Role.ToString(), account.PasswordResetRequired });
    }

    [HttpPost("salespersons")]
    public async Task<IActionResult> CreateSalesperson([FromBody] CreateSalespersonDto dto)
    {
        var dealerId = await GetDealerIdAsync();
        if (dealerId is null) return Forbid();

        if (!AccountManagementService.ValidIdentity(dto.Name, dto.Email) || !AccountManagementService.ValidTemporaryPassword(dto.TempPassword))
            return BadRequest("A name and a valid temporary password of 8 to 72 UTF-8 bytes are required.");

        var email = dto.Email.Trim().ToLowerInvariant();
        // The dealer and role are derived from the authenticated account, never the request.
        await using var transaction = await AccountCreationGuard.BeginAsync(_db);
        if (await GetDealerIdAsync() != dealerId) return Forbid();
        if (await AccountCreationGuard.EmailExistsAsync(_db, email))
            return Conflict("Email already exists.");

        var account = new Account
        {
            Name = dto.Name.Trim(), Email = email,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.TempPassword),
            Role = AccountRole.Salesperson, DealerId = dealerId,
            CustomerId = null, PasswordResetRequired = true
        };
        _db.Accounts.Add(account);
        await _db.SaveChangesAsync();
        await transaction.CommitAsync();

        return StatusCode(201, new { account.Id, account.Name, account.Email,
            Role = account.Role.ToString(), account.DealerId, account.PasswordResetRequired });
    }

    private IQueryable<Account> Salespersons(Guid dealerId) => _db.Accounts
        .Where(a => a.Role == AccountRole.Salesperson && a.DealerId == dealerId && a.CustomerId == null);

    [HttpGet("salespersons")]
    public async Task<IActionResult> GetSalespersons()
    {
        var actor = await UnitAccess.CurrentAccountAsync(_db, User);
        if (actor?.Role != AccountRole.Dealer || actor.DealerId is not Guid dealerId || actor.CustomerId != null)
            return Forbid();

        var units = UnitAccess.Scope(_db, actor);
        var salespersons = await Salespersons(dealerId)
            .OrderBy(a => a.Name).ThenBy(a => a.Id)
            .Select(a => new { a.Id, a.Name, a.Email, a.PasswordResetRequired, a.IsActive, Version = a.TokenVersion,
                AssignedUnitCount = units.Count(u => u.SalespersonAccountId == a.Id) })
            .ToListAsync();
        return Ok(salespersons);
    }

    [HttpGet("salespersons/{salespersonId:guid}/units")]
    public async Task<IActionResult> GetSalespersonUnits(Guid salespersonId)
    {
        var actor = await UnitAccess.CurrentAccountAsync(_db, User);
        if (actor?.Role != AccountRole.Dealer || actor.DealerId is not Guid dealerId || actor.CustomerId != null)
            return Forbid();
        if (!await Salespersons(dealerId).AnyAsync(a => a.Id == salespersonId))
            return NotFound("Salesperson not found.");

        var query = UnitAccess.Scope(_db, actor)
            .Where(u => u.SalespersonAccountId == salespersonId)
            .OrderBy(u => u.UnitName).ThenBy(u => u.Id);
        var units = await UnitOwnershipProjection.ReadAsync(query, actor.Role);
        return Ok(units);
    }

    [HttpPut("units/{unitId:guid}/salesperson")]
    public async Task<IActionResult> SetSalesperson(Guid unitId, [FromBody] AssignSalespersonDto dto)
    {
        var actor = await UnitAccess.CurrentAccountAsync(_db, User);
        if (actor?.Role != AccountRole.Dealer || actor.DealerId is not Guid dealerId || actor.CustomerId != null)
            return Forbid();

        var scope = UnitAccess.Scope(_db, actor);
        var unit = await scope.AsNoTracking().SingleOrDefaultAsync(u => u.Id == unitId);
        if (unit is null) return NotFound("Unit not found.");

        var sellerId = dto.SalespersonAccountId;
        var eligible = Salespersons(dealerId).Where(a => a.IsActive);
        if (sellerId.HasValue && !await eligible.AnyAsync(a => a.Id == sellerId))
            return NotFound("Salesperson not found.");

        // Recheck dealer ownership, previous responsibility and target eligibility
        // in the actual update, so a concurrent transfer cannot be overwritten.
        var updated = await scope.Where(u => u.Id == unitId &&
                u.SalespersonAccountId == unit.SalespersonAccountId &&
                (!sellerId.HasValue || eligible.Any(a => a.Id == sellerId)))
            .ExecuteUpdateAsync(setters => setters.SetProperty(u => u.SalespersonAccountId, sellerId));

        return updated == 1 ? NoContent() : Conflict("Unit responsibility changed. Refresh and retry.");
    }

    [HttpGet("accounts")]
    public async Task<IActionResult> GetAccounts()
    {
        var dealerId = await GetDealerIdAsync();
        if (dealerId == null) return Forbid();

        var accounts = await _db.Accounts
            .Where(a => ((a.Role == AccountRole.Dealer || a.Role == AccountRole.Salesperson) &&
                         a.DealerId == dealerId && a.CustomerId == null) ||
                        (a.Role == AccountRole.Customer && a.CustomerId.HasValue &&
                         (a.DealerId == null || a.DealerId == dealerId) &&
                         _db.Customers.Any(c => c.Id == a.CustomerId && c.DealerId == dealerId)))
            .Select(a => new { a.Id, a.Email, a.Name, a.Role, a.DealerId, a.CustomerId,
                DealerName = a.Dealer == null ? null : a.Dealer.Name,
                CustomerName = a.Customer == null ? null : a.Customer.Name,
                a.IsActive, a.PasswordResetRequired, Version = a.TokenVersion,
                CanManage = a.Role != AccountRole.Dealer, CanDeactivate = a.Role != AccountRole.Dealer })
            .ToListAsync();

        return Ok(accounts);
    }

    [HttpPut("accounts/{accountId:guid}")]
    public async Task<IActionResult> UpdateAccount(Guid accountId, UpdateAccountDto dto) =>
        ManagementResult(await AccountManagementService.UpdateAsync(_db, User, accountId, dto));

    [HttpPut("accounts/{accountId:guid}/status")]
    public async Task<IActionResult> SetAccountStatus(Guid accountId, SetAccountStatusDto dto) =>
        ManagementResult(await AccountManagementService.SetStatusAsync(_db, User, accountId, dto));

    [HttpPut("accounts/{accountId:guid}/password-reset")]
    public async Task<IActionResult> ResetAccountPassword(Guid accountId, ResetAccountPasswordDto dto) =>
        ManagementResult(await AccountManagementService.ResetPasswordAsync(_db, User, accountId, dto));

    [HttpGet("accounts/{accountId:guid}/assigned-units")]
    public async Task<IActionResult> GetManagedAccountUnits(Guid accountId) =>
        ManagementResult(await AccountManagementService.AssignedUnitsAsync(_db, User, accountId));

    private IActionResult ManagementResult(AccountManagementResult result) => result.StatusCode == 204 ?
        NoContent() : StatusCode(result.StatusCode, result.Data ?? result.Message);

    [HttpPost("units/assign")]
    public async Task<IActionResult> AssignUnit([FromBody] AssignUnitDto dto)
    {
        var actor = await UnitAccess.CurrentAccountAsync(_db, User);
        if (actor?.Role != AccountRole.Dealer || actor.DealerId is null || actor.CustomerId != null) return Forbid();
        var result = await UnitAssignmentService.AssignAsync(_db, actor, dto);
        return StatusCode(result.StatusCode, (object?)result.Unit ?? result.Message);
    }
}
