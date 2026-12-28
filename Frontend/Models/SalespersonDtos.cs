using System.ComponentModel.DataAnnotations;

namespace Frontend.Models;

public sealed class CreateSalespersonDto
{
    [Required, StringLength(150)] public string Name { get; set; } = "";
    [Required, EmailAddress, StringLength(254)] public string Email { get; set; } = "";
    [Required, StringLength(72, MinimumLength = 8)] public string TempPassword { get; set; } = "";
}

public sealed class SalespersonDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public int AssignedUnitCount { get; set; }
    public bool PasswordResetRequired { get; set; }
    public bool IsActive { get; set; } = true;
    public long Version { get; set; }
}

public sealed record DealerRosterSnapshot(List<AccountDto> Accounts, List<CustomerDto> Customers);

public sealed class CustomerAccountOption
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public Guid? CustomerId { get; set; }
    public string CustomerName { get; set; } = "";
}

public sealed class UpdateUnitDetailsDto
{
    public string? UnitName { get; set; }
    public string? Location { get; set; }
}
