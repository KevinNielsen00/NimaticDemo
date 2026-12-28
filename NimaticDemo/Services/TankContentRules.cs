namespace Backend.Services;

public static class TankContentRules
{
    public const int MaxLength = 120;

    public static bool TryNormalize(string? value, out string content)
    {
        content = value?.Trim() ?? string.Empty;
        return content.Length is > 0 and <= MaxLength && !content.Any(char.IsControl);
    }

    public const string ValidationMessage = "Tank content is required and must be 1–120 characters of single-line text.";
}
