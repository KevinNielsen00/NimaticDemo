namespace Frontend.Models;

public sealed class UpdateAccountDto
{
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public long ExpectedVersion { get; set; }
}

public sealed class SetAccountStatusDto
{
    public bool IsActive { get; set; }
    public long ExpectedVersion { get; set; }
}

public sealed class ResetAccountPasswordDto
{
    public string TempPassword { get; set; } = "";
    public long ExpectedVersion { get; set; }
}
