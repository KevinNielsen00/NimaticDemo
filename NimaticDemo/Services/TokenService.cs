using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Globalization;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using Backend.Models;

namespace Backend.Services;

public class TokenService
{
    public const string TokenVersionClaim = "tokenVersion";
    private readonly IConfiguration _configuration;

    public TokenService(IConfiguration configuration)
    {
        _configuration = configuration;
    }

    public string CreateToken(Account account)
    {
        var jwtSettings = _configuration.GetSection("Jwt");

        var key = jwtSettings["Key"]
                  ?? throw new Exception("JWT Key is missing");

        var issuer = jwtSettings["Issuer"]
                     ?? throw new Exception("JWT Issuer is missing");

        var audience = jwtSettings["Audience"]
                       ?? throw new Exception("JWT Audience is missing");

        var claims = new List<Claim>
        {
            new Claim(JwtRegisteredClaimNames.Sub, account.Id.ToString()),
            new Claim(JwtRegisteredClaimNames.UniqueName, account.Name),
            new Claim(JwtRegisteredClaimNames.Email, account.Email),
            new Claim(ClaimTypes.NameIdentifier, account.Id.ToString()),
            new Claim(ClaimTypes.Role, account.Role.ToString()),
            new Claim("passwordResetRequired", account.PasswordResetRequired ? "true" : "false"),
            new Claim(TokenVersionClaim, account.TokenVersion.ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64)
        };

        if (account.DealerId.HasValue)
        {
            claims.Add(new Claim("dealerId", account.DealerId.Value.ToString()));
        }

        if (account.CustomerId.HasValue)
        {
            claims.Add(new Claim("customerId", account.CustomerId.Value.ToString()));
        }

        var securityKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key));
        var credentials = new SigningCredentials(securityKey, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: issuer,
            audience: audience,
            claims: claims,
            expires: DateTime.UtcNow.AddDays(7),
            signingCredentials: credentials
        );

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
