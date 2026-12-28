using Frontend.Models;

namespace Frontend.Services;

public static class TankContentUi
{
    public const int MaxLength = 120;

    public static bool IsValid(string? value)
    {
        var trimmed = value?.Trim() ?? "";
        return trimmed.Length is > 0 and <= MaxLength && !trimmed.Any(char.IsControl);
    }

    public static bool RequiresContent(AccountRole targetRole) => targetRole == AccountRole.Customer;

    public static bool CanEdit(UnitDto? unit, AccountRole role) =>
        OwnershipUi.CanManageUnits(role) && unit?.OwnershipStatus == "CustomerAssigned";

    public static bool CanSave(UnitDto? unit, AccountRole role, string? value) =>
        CanEdit(unit, role) && IsValid(value) && value!.Trim() != unit!.TankContent;
}
