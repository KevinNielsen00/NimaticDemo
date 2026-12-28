using Frontend.Models;

namespace Frontend.Services;

public static class MeasurementHistoryUi
{
    public static bool IsPageSizeAllowed(int size) => size is 10 or 25 or 50 or 100;

    // Keep page requests within the backend's integer-offset limit.
    public static int LastPage(MeasurementPageDto page) =>
        (int)Math.Clamp(page.TotalPages, 1, (long)int.MaxValue / page.PageSize + 1);

    public static string RangeLabel(MeasurementPageDto page) => page.Items.Count == 0
        ? $"Showing 0 of {page.TotalCount:N0} measurements"
        : $"Showing {((long)page.Page - 1) * page.PageSize + 1:N0}–{((long)page.Page - 1) * page.PageSize + page.Items.Count:N0} of {page.TotalCount:N0} measurements";

    public static IReadOnlyList<int> VisiblePages(MeasurementPageDto page)
    {
        var last = LastPage(page);
        var pages = new SortedSet<int> { 1, last };
        for (var i = Math.Max(1L, (long)page.Page - 1); i <= Math.Min(last, (long)page.Page + 1); i++)
            pages.Add((int)i);
        return pages.ToArray();
    }

    // A deletion on another session may invalidate the selected page.
    public static async Task<MeasurementPageDto> ReadPageAsync(ApiService api, Guid unitId, int page, int size)
    {
        var result = await api.GetMeasurementPageAsync(unitId, page, size);
        var last = LastPage(result);
        if (result.Page > last)
            result = await api.GetMeasurementPageAsync(unitId, last, size);
        return result;
    }

    public sealed record LiveHistory(MeasurementPageDto? Replacement, MeasurementDto? Latest, bool HistoryPaused);

    public static async Task<LiveHistory> ReadLiveAsync(ApiService api, Guid unitId, MeasurementPageDto current)
    {
        if (current.Page == 1)
        {
            var first = await ReadPageAsync(api, unitId, 1, current.PageSize);
            return new(first, first.Items.FirstOrDefault(), false);
        }

        // Keep older rows, their counts and their export snapshot untouched.
        // The latest endpoint performs current REST authorization on every event.
        try
        {
            return new(null, await api.GetLatestMeasurementAsync(unitId), true);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // The legacy latest endpoint uses 404 for both inaccessible units
            // and empty history. A scoped page request distinguishes the cases.
            var page = await ReadPageAsync(api, unitId, 1, current.PageSize);
            if (page.TotalCount == 0) return new(page, null, false);
            return new(null, page.Items.FirstOrDefault(), true);
        }
    }
}
