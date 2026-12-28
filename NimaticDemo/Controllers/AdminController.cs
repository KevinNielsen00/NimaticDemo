using Backend.Data;
using Backend.DTOs.Admin;
using Backend.Models;
using Backend.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Backend.Controllers;

[ApiController]
[Route("api/admin")]
[Authorize(Roles = "Admin")]
public class AdminController : ControllerBase
{
    private readonly AppDbContext _db;

    public AdminController(AppDbContext db)
    {
        _db = db;
    }

    [HttpPost("dealers")]
    public async Task<IActionResult> CreateDealer([FromBody] CreateDealerDto dto)
    {
        if (!await IsCurrentAdminAsync()) return Forbid();
        try
        {
            var dealer = new Dealer { Name = dto.Name };
            _db.Add(dealer);
            await _db.SaveChangesAsync();

            return Ok(new { Id = dealer.Id, Name = dealer.Name });
        }
        catch (Exception ex)
        {

            return Problem(title: "Could not create dealer", detail: ex.Message);
        }
    }

    [HttpGet("dealers")]
    public async Task<IActionResult> GetDealers()
    {
        if (!await IsCurrentAdminAsync()) return Forbid();
        var dealers = await _db.Dealers
            .Select(d => new { d.Id, d.Name })
            .ToListAsync();
        return Ok(dealers);
    }

    [HttpPost("customers")]
    public async Task<IActionResult> CreateCustomer([FromBody] CreateCustomerDto dto)
    {
        if (!await IsCurrentAdminAsync()) return Forbid();
        try
        {
            var dealer = await _db.Dealers.FindAsync(dto.DealerId);
            if (dealer == null) return BadRequest("Dealer not found.");

            var customer = new Customer { Name = dto.Name, DealerId = dealer.Id };
            _db.Add(customer);
            await _db.SaveChangesAsync();

            return Ok(new { Id = customer.Id, Name = customer.Name, DealerId = customer.DealerId });
        }
        catch (Exception ex)
        {
            return Problem(title: "Could not create customer", detail: ex.Message);
        }
    }

    [HttpGet("customers")]
    public async Task<IActionResult> GetCustomers([FromQuery] Guid? dealerId = null)
    {
        if (!await IsCurrentAdminAsync()) return Forbid();
        var q = _db.Customers.AsQueryable();
        if (dealerId.HasValue) q = q.Where(c => c.DealerId == dealerId.Value);

        var customers = await q.Select(c => new { c.Id, c.Name, c.DealerId }).ToListAsync();
        return Ok(customers);
    }

    [HttpPost("accounts")]
    public async Task<IActionResult> CreateAccount([FromBody] CreateAccountDto dto)
    {
        if (!await IsCurrentAdminAsync()) return Forbid();
        if (!AccountManagementService.ValidIdentity(dto.Name, dto.Email) || !AccountManagementService.ValidTemporaryPassword(dto.TempPassword))
            return BadRequest("A valid name, email and temporary password are required.");
        try
        {
            var email = dto.Email.Trim().ToLowerInvariant();
            await using var transaction = await AccountCreationGuard.BeginAsync(_db);
            if (!await IsCurrentAdminAsync()) return Forbid();
            if (await AccountCreationGuard.EmailExistsAsync(_db, email))
                return BadRequest("Email already exists.");

            if (dto.Role is not (AccountRole.Admin or AccountRole.Dealer or AccountRole.Customer))
                return BadRequest("Use the appropriate account creation workflow.");

            Guid? dealerId = null;
            Guid? customerId = null;
            if (dto.Role == AccountRole.Dealer)
            {
                if (dto.DealerId is not Guid requestedDealer || dto.CustomerId.HasValue ||
                    !await _db.Dealers.AnyAsync(d => d.Id == requestedDealer))
                    return BadRequest("A valid dealer organization is required.");
                dealerId = requestedDealer;
            }
            else if (dto.Role == AccountRole.Customer)
            {
                if (dto.CustomerId is not Guid requestedCustomer)
                    return BadRequest("A valid customer is required.");
                var customer = await _db.Customers.FindAsync(requestedCustomer);
                if (customer is null || (dto.DealerId.HasValue && dto.DealerId != customer.DealerId))
                    return BadRequest("A valid customer and matching dealer are required.");
                dealerId = customer.DealerId;
                customerId = customer.Id;
            }
            var account = new Account
            {
                Name = dto.Name.Trim(),
                Email = email,
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.TempPassword),
                Role = dto.Role,
                DealerId = dealerId,
                CustomerId = customerId,
                PasswordResetRequired = true
            };

            _db.Add(account);
            await _db.SaveChangesAsync();
            await transaction.CommitAsync();

            return Ok(new { Id = account.Id, Email = account.Email, Role = account.Role.ToString(), PasswordResetRequired = account.PasswordResetRequired });
        }
        catch (Exception ex)
        {
            return Problem(title: "Could not create account", detail: ex.Message);
        }
    }

    [HttpGet("accounts")]
    public async Task<IActionResult> GetAccounts([FromQuery] Guid? dealerId = null, [FromQuery] Guid? customerId = null)
    {
        var actor = await UnitAccess.CurrentAccountAsync(_db, User);
        if (actor?.Role != AccountRole.Admin) return Forbid();
        var q = _db.Accounts.AsQueryable();

        if (dealerId.HasValue)
            q = q.Where(a => a.DealerId == dealerId.Value);

        if (customerId.HasValue)
            q = q.Where(a => a.CustomerId == customerId.Value);

        var accounts = await q.Select(a => new
        {
            a.Id,
            a.Email,
            a.Name,
            a.Role,
            a.DealerId,
            a.CustomerId,
            a.IsActive, a.PasswordResetRequired, Version = a.TokenVersion,
            CanManage = true, CanDeactivate = a.Id != actor.Id
        }).ToListAsync();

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
        if (actor?.Role != AccountRole.Admin) return Forbid();
        var result = await UnitAssignmentService.AssignAsync(_db, actor, dto);
        return StatusCode(result.StatusCode, (object?)result.Unit ?? result.Message);
    }
    [HttpGet("accounts/{accountId:guid}/units")]
    public async Task<IActionResult> GetAccountUnits(Guid accountId)
    {
        if (!await IsCurrentAdminAsync()) return Forbid();
        var accountExists = await _db.Accounts
            .AnyAsync(a => a.Id == accountId);

        if (!accountExists)
            return NotFound("Account not found.");

        var units = await UnitOwnershipProjection.ReadAsync(_db.Units.Where(u => u.AccountId == accountId), AccountRole.Admin);

        return Ok(units);
    }

    [HttpDelete("accounts/{accountId:guid}/units/{unitId:guid}")]
    public async Task<IActionResult> RemoveUnitFromAccount(
        Guid accountId,
        Guid unitId)
    {
        if (!await IsCurrentAdminAsync()) return Forbid();
        var updated = await _db.Units
            .Where(u =>
                u.Id == unitId &&
                u.AccountId == accountId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(u => u.AccountId, (Guid?)null)
                .SetProperty(u => u.CustomerId, (Guid?)null)
                .SetProperty(u => u.DealerId, (Guid?)null)
                  .SetProperty(u => u.SalespersonAccountId, (Guid?)null)
                  .SetProperty(u => u.TankContent, (string?)null));

        if (updated != 1)
            return NotFound("Unit is not assigned to this account.");

        return NoContent();
    }

    [HttpDelete("units/{unitId:guid}")]
    public async Task<IActionResult> DeleteUnit(Guid unitId)
    {
        if (!await IsCurrentAdminAsync()) return Forbid();
        var unit = await _db.Units
            .FirstOrDefaultAsync(u => u.Id == unitId);

        if (unit is null)
            return NotFound("Unit not found.");

        _db.Units.Remove(unit);
        await _db.SaveChangesAsync();

        return NoContent();
    }
    private async Task<bool> IsCurrentAdminAsync() =>
        (await UnitAccess.CurrentAccountAsync(_db, User))?.Role == AccountRole.Admin;
}
