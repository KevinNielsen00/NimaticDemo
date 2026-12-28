using Backend.Data;
using Backend.DTOs.Admin;
using Backend.Models;
using Backend.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Backend.Controllers;

[ApiController]
[Route("api/salesperson")]
[Authorize(Roles = "Salesperson")]
public class SalespersonController(AppDbContext db) : ControllerBase
{
    [HttpPost("units/assign")]
    public async Task<IActionResult> AssignUnit([FromBody] AssignUnitDto dto)
    {
        var actor = await UnitAccess.CurrentAccountAsync(db, User);
        if (actor?.Role != AccountRole.Salesperson || actor.DealerId is null || actor.CustomerId != null)
            return Forbid();

        var result = await UnitAssignmentService.AssignAsync(db, actor, dto);
        return StatusCode(result.StatusCode, (object?)result.Unit ?? result.Message);
    }

    [HttpGet("customer-accounts")]
    public async Task<IActionResult> GetCustomerAccounts()
    {
        var actor = await UnitAccess.CurrentAccountAsync(db, User);
        if (actor?.Role != AccountRole.Salesperson || actor.DealerId is not Guid dealerId || actor.CustomerId != null)
            return Forbid();

        // Only the fields needed to choose a destination; never passwords,
        // email addresses or accounts belonging to a different dealer.
        var accounts = await db.Accounts
            .Where(a => a.IsActive && a.Role == AccountRole.Customer && a.Customer != null &&
                a.Customer.DealerId == dealerId && (a.DealerId == null || a.DealerId == dealerId))
            .OrderBy(a => a.Customer!.Name).ThenBy(a => a.Name).ThenBy(a => a.Id)
            .Select(a => new { a.Id, a.Name, a.CustomerId, CustomerName = a.Customer!.Name })
            .ToListAsync();
        return Ok(accounts);
    }
}
