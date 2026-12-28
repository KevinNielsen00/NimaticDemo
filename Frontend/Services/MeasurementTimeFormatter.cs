using Microsoft.JSInterop;

namespace Frontend.Services;

public static class MeasurementTimeFormatter
{
    // The browser owns the selected time zone. Transfer all timestamps in one
    // Blazor Server interop call instead of one round trip per row.
    public static async Task<Dictionary<DateTime, string>> FormatAsync(IJSRuntime js, IEnumerable<DateTime?> timestamps)
    {
        var dates = timestamps.Where(t => t.HasValue).Select(t => t!.Value).Distinct().ToArray();
        if (dates.Length == 0) return new();
        var utc = dates.Select(t => DateTime.SpecifyKind(t, DateTimeKind.Utc).ToString("O")).ToArray();
        var formatted = await js.InvokeAsync<string[]>("timeZoneManager.formatDateTimes", (object)utc);
        if (formatted.Length != dates.Length)
            throw new InvalidOperationException("Unexpected number of formatted timestamps.");
        return dates.Select((date, index) => (date, formatted[index])).ToDictionary(x => x.date, x => x.Item2);
    }

    public static string? Get(Dictionary<DateTime, string> times, DateTime? timestamp) =>
        timestamp.HasValue ? times.GetValueOrDefault(timestamp.Value) : null;
}
