namespace Frontend.Services;

public static class TelemetryDisplay
{
    // Provisional display categories, not thresholds specified by the firmware.
    public static string SignalLabel(int? signalQuality) => signalQuality switch
    {
        null => "Not reported",
        99 => "Unknown",
        >= 0 and <= 4 => "Very weak",
        >= 5 and <= 9 => "Weak",
        >= 10 and <= 19 => "Moderate",
        >= 20 and <= 29 => "Good",
        >= 30 and <= 31 => "Excellent",
        _ => "Unknown"
    };

    public static int SignalBars(int? signalQuality) => signalQuality switch
    {
        >= 0 and <= 4 => 1,
        >= 5 and <= 9 => 2,
        >= 10 and <= 19 => 3,
        >= 20 and <= 29 => 4,
        >= 30 and <= 31 => 5,
        _ => 0
    };

    public static string SignalBadgeClass(int? signalQuality) => SignalBars(signalQuality) switch
    {
        0 => "text-bg-secondary",
        1 or 2 => "text-bg-danger",
        3 => "text-bg-warning",
        _ => "text-bg-success"
    };

    public static string SignalValue(int? signalQuality) => signalQuality switch
    {
        null => "—",
        99 => "99 (unknown)",
        >= 0 and <= 31 => signalQuality.Value.ToString(),
        _ => "Unknown"
    };

    public static string ModeLabel(int? mode) => mode switch
    {
        null => "Not reported",
        0 => "Normal",
        1 => "Auto-short",
        2 => "Shorttest",
        _ => "Unknown"
    };

    public static string Duration(int? seconds)
    {
        if (seconds is null or < 0)
            return "Not reported";

        var duration = TimeSpan.FromSeconds(seconds.Value);
        var parts = new List<string>();
        if (duration.Days > 0) parts.Add($"{duration.Days} d");
        if (duration.Hours > 0) parts.Add($"{duration.Hours} h");
        if (duration.Minutes > 0) parts.Add($"{duration.Minutes} min");
        if (duration.Seconds > 0 || parts.Count == 0) parts.Add($"{duration.Seconds} s");
        return string.Join(" ", parts);
    }

    public static string Flag(bool? value) => value switch
    {
        true => "On",
        false => "Off",
        null => "Not reported"
    };
}
