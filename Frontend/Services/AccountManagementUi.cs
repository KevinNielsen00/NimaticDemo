using System.ComponentModel.DataAnnotations;
using System.Text;
using Frontend.Models;

namespace Frontend.Services;

public static class AccountManagementUi
{
    public static bool CanManage(AccountDto account) => account.CanManage && account.Version > 0;
    public static bool CanDeactivate(AccountDto account) => CanManage(account) && account.CanDeactivate && account.IsActive;

    public static bool ValidIdentity(string name, string email) => !string.IsNullOrWhiteSpace(name) &&
        name.Trim().Length <= 150 && !name.Contains('\0') && !string.IsNullOrWhiteSpace(email) &&
        email.Trim().Length <= 254 && !email.Contains('\0') && new EmailAddressAttribute().IsValid(email.Trim());

    public static bool ValidPassword(string password) => !string.IsNullOrWhiteSpace(password) &&
        password.Length >= 8 && Encoding.UTF8.GetByteCount(password) <= 72 && !password.Contains('\0');

    public static string Organization(AccountDto account, IEnumerable<DealerDto> dealers, IEnumerable<CustomerDto> customers) =>
        account.Role == AccountRole.Admin ? "Nimatic" :
        account.Role == AccountRole.Customer ? customers.FirstOrDefault(c => c.Id == account.CustomerId)?.Name ?? account.CustomerName ?? "Not linked" :
        dealers.FirstOrDefault(d => d.Id == account.DealerId)?.Name ?? account.DealerName ?? "Not linked";

    public static IEnumerable<AccountDto> Filter(IEnumerable<AccountDto> accounts, string search, string role, string status,
        IEnumerable<DealerDto> dealers, IEnumerable<CustomerDto> customers)
    {
        var term = search.Trim();
        return accounts.Where(a => (role.Length == 0 || a.Role.ToString() == role) &&
            (status.Length == 0 || (status == "active" && a.IsActive) || (status == "inactive" && !a.IsActive)) &&
            (term.Length == 0 || a.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
             a.Email.Contains(term, StringComparison.OrdinalIgnoreCase) || Organization(a, dealers, customers).Contains(term, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.Email, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.Id);
    }
}
