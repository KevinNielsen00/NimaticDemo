using System.Globalization;

namespace Nimatic.Shared;

public static class MeasurementCsv
{
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("da-DK");

    public static bool TryTimeZone(string? id, out TimeZoneInfo zone)
    {
        zone = TimeZoneInfo.Utc;
        return id is ("Europe/Copenhagen" or "UTC" or "Europe/London" or "Europe/Berlin" or "America/New_York" or "America/Los_Angeles")
            && TimeZoneInfo.TryFindSystemTimeZoneById(id, out zone!);
    }

    public static string Header(bool technical) =>
        "Level;Depth (cm);Restarts;Battery;Temperature (°C);Measured At;CSQ;Run Mode;Sleep (s)" +
        (technical ? ";Network Registration (s)" : "");

    public static string Row(double fill, int depth, int restarts, decimal battery, decimal temperature,
        DateTime measuredAt, int? signal, int? mode, int? sleep, int? registration, TimeZoneInfo zone, bool technical)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(measuredAt, DateTimeKind.Utc), zone);
        var row = string.Join(";", fill.ToString("0.0", Culture), depth.ToString(Culture), restarts.ToString(Culture),
            battery.ToString("0.00", Culture), temperature.ToString("0.0", Culture),
            local.ToString("dd-MM-yyyy HH':'mm':'ss", Culture), signal?.ToString(Culture) ?? "",
            mode?.ToString(Culture) ?? "", sleep?.ToString(Culture) ?? "");
        return technical ? row + ";" + (registration?.ToString(Culture) ?? "") : row;
    }
}
