namespace Backend.Services;

public static class PasswordPolicy
{
    // These are retired, publicly known legacy seed passwords, not credentials
    // for newly created accounts. Deny them even if a legacy account was renamed.
    public static bool IsRetiredDefault(string? password) =>
        password is "Admin123!" or "Dealer123!" or "Customer123!";
}
