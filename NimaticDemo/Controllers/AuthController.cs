using Backend.Data;
using Backend.DTOs.Auth;
using Backend.Models;
using Backend.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Text;

namespace Backend.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AuthController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly TokenService _tokenService;

    public AuthController(AppDbContext db, TokenService tokenService)
    {
        _db = db;
        _tokenService = tokenService;
    }

    [HttpPost("register")]
    public IActionResult Register() =>
        StatusCode(410, "Public registration is disabled. Contact your administrator or dealer.");
    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Email) || string.IsNullOrWhiteSpace(dto.Password))
            return BadRequest("Email og password skal udfyldes.");

        if (PasswordPolicy.IsRetiredDefault(dto.Password) || dto.Password.Contains('\0') || Encoding.UTF8.GetByteCount(dto.Password) > 72)
            return Unauthorized("Forkert email eller password.");

        var email = dto.Email.Trim().ToLowerInvariant();

        var account = await _db.Accounts.FirstOrDefaultAsync(a => a.Email == email);
        if (account == null || !account.IsActive)
            return Unauthorized("Forkert email eller password.");

        var passwordValid = BCrypt.Net.BCrypt.Verify(dto.Password, account.PasswordHash);
        if (!passwordValid)
            return Unauthorized("Forkert email eller password.");

        var token = _tokenService.CreateToken(account);

        return Ok(new AuthResponseDto
        {
            Token = token,
            Email = account.Email,
            MustChangePassword = account.PasswordResetRequired
        });
    }

    [Authorize]
    [AllowPasswordReset]
    [HttpPut("change-password")]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.NewPassword))
            return BadRequest("New password is required.");

        if (dto.NewPassword.Length < 8 || Encoding.UTF8.GetByteCount(dto.NewPassword) > 72 || dto.NewPassword.Contains('\0'))
            return BadRequest("New password must be at least 8 characters and no more than 72 UTF-8 bytes.");

        if (PasswordPolicy.IsRetiredDefault(dto.NewPassword))
            return BadRequest("Choose a password other than a retired default password.");

        var sub = User.FindFirstValue(ClaimTypes.NameIdentifier)
                  ?? User.FindFirstValue(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Sub);

        if (string.IsNullOrWhiteSpace(sub) || !Guid.TryParse(sub, out var userId))
            return Unauthorized();

        var account = await _db.Accounts.FindAsync(userId);

        if (account == null || !AccountSession.Matches(account, User, allowPasswordReset: true))
            return Unauthorized();

        if (!account.PasswordResetRequired)
        {
            if (string.IsNullOrWhiteSpace(dto.CurrentPassword))
                return BadRequest("Current password required.");

            if (!BCrypt.Net.BCrypt.Verify(dto.CurrentPassword, account.PasswordHash))
                return Unauthorized("Current password incorrect.");
        }

        account.PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.NewPassword);
        account.PasswordResetRequired = false;
        account.TokenVersion = checked(account.TokenVersion + 1);
        try { await _db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException) { return Unauthorized(); }

        return NoContent();
    }
}
