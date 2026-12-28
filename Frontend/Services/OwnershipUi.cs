using Frontend.Models;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;

namespace Frontend.Services;

public static class OwnershipUi
{
    // Display decisions only. The API remains authoritative for all actions.
    public static bool RequiresPasswordChange(string? jwt) => ReadClaims(jwt)
        .Any(c => c.Type == "passwordResetRequired" && string.Equals(c.Value, "true", StringComparison.OrdinalIgnoreCase));

    public static string? Role(string? jwt) => ReadClaims(jwt)
        .FirstOrDefault(c => c.Type is "role" or "roles" || c.Type == ClaimTypes.Role)?.Value;

    private static IEnumerable<Claim> ReadClaims(string? jwt)
    {
        if (string.IsNullOrWhiteSpace(jwt)) return [];
        try { return new JwtSecurityTokenHandler().ReadJwtToken(jwt.Trim('"')).Claims; }
        catch { return []; }
    }

    public static string StartPage(string? jwt) => RequiresPasswordChange(jwt) ? "/change-password" : "/dashboard";

    public static string UnitLabel(UnitDto u) => string.IsNullOrWhiteSpace(u.UnitName) ? u.MacAddress : $"{u.UnitName} ({u.MacAddress})";

    public static string OwnershipLabel(string? status) => status switch
    {
        "InInventory" => "In Inventory", "DealerStock" => "Dealer Stock",
        "CustomerAssigned" => "Customer assigned", "ReviewRequired" => "Needs review", _ => "Ownership unavailable"
    };

    public static IEnumerable<AccountDto> AdminAssignmentTargets(UnitDto? unit, IEnumerable<AccountDto> accounts,
        IEnumerable<CustomerDto> customers) => unit == null ? [] : accounts.Where(a =>
        a.IsActive && ((a.Role == AccountRole.Dealer && a.DealerId.HasValue && a.CustomerId == null) ||
        (a.Role == AccountRole.Customer && unit.DealerId.HasValue && a.CustomerId.HasValue &&
         (a.DealerId == null || a.DealerId == unit.DealerId) &&
         customers.Any(c => c.Id == a.CustomerId && c.DealerId == unit.DealerId))));

    public static bool CanManageUnits(AccountRole role) => role is AccountRole.Admin or AccountRole.Dealer or AccountRole.Salesperson;

    public static bool CanDeleteMeasurements(string? role) => role is "Admin" or "Dealer" or "Customer";

    public static string ErrorMessage(Exception error) => error is HttpRequestException http ? http.StatusCode switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "Access denied. Sign in again or contact your administrator.",
        HttpStatusCode.NotFound => "The selected item is no longer available. Refresh and retry.",
        HttpStatusCode.Conflict => "The item already exists or its assignment changed. Refresh and retry.",
        HttpStatusCode.BadRequest => "The request was rejected. Check the selected values.",
        _ => "The server could not complete the request. Please try again."
    } : "The operation could not be completed. Please try again.";
}
