using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Backend.Data;
using Backend.Models;
using Frontend.Services;
using Microsoft.EntityFrameworkCore;
using Npgsql;

internal static class HistoryAcceptance
{
    // Called only inside the isolated E2E database. Insert historical readings
    // efficiently rather than flooding the MQTT test broker with fake traffic.
    public static Task<int> SeedAsync(AppDbContext db, Guid unitId, int count) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "Measurements" ("Id", "UnitId", "Depth", "Restarts", "Battery", "Temperature", "MeasuredAt",
                "SignalQuality", "NetworkRegistrationSeconds", "RunMode", "NextSleepSeconds")
            SELECT gen_random_uuid(), {unitId}, 5 + n % 80, n % 20, 3.4, 19.5,
                {DateTime.UtcNow.AddMinutes(-1)} - n * interval '1 minute', 20, 12, 1, 3600
            FROM generate_series(1, {count}) AS n
            """);

    public static async Task<WebApplication> StartProxyAsync(string apiUrl)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing", Args = [] });
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddHttpClient(MeasurementDownloadService.ClientName, client =>
        {
            client.BaseAddress = new Uri(apiUrl.TrimEnd('/') + "/");
            client.Timeout = Timeout.InfiniteTimeSpan;
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        builder.Services.AddSingleton<MeasurementDownloadService>();
        var proxy = builder.Build();
        proxy.MapPost("/downloads/measurements", (HttpContext context, MeasurementDownloadService downloads) => downloads.ServeAsync(context));
        await proxy.StartAsync();
        return proxy;
    }

    public static HttpRequestMessage DownloadRequest(string ticket) => new(HttpMethod.Post, "/downloads/measurements")
    {
        Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["ticket"] = ticket })
    };

    public static async Task RunBenchmarkAsync(WebApplication backend, string apiUrl, HttpClient customer,
        Guid dealerId, Guid customerId, Guid accountId, string connectionString)
    {
        const int rowCount = 100_000;
        var unit = new Unit { MacAddress = "02" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(),
            UnitName = "Synthetic history benchmark", DealerId = dealerId, CustomerId = customerId, AccountId = accountId };
        using (var scope = backend.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Units.Add(unit);
            await db.SaveChangesAsync();
            var inserted = await SeedAsync(db, unit.Id, rowCount);
            if (inserted != rowCount) throw new Exception("Benchmark fixture was not fully seeded.");
            await db.Database.ExecuteSqlRawAsync("ANALYZE \"Measurements\"");
        }
        var path = $"/api/units/{unit.Id}/measurements";
        var variants = new[] { ("Legacy100", path), ("First25", path + "/page?page=1&pageSize=25"),
            ("Middle25", path + "/page?page=2000&pageSize=25"), ("Last25", path + "/page?page=4000&pageSize=25") };
        var samples = variants.ToDictionary(v => v.Item1, _ => new List<double>());
        var sizes = new Dictionary<string, int>();
        // Warm each path, then alternate forward/reverse order to reduce cache bias.
        for (var trial = -1; trial < 9; trial++)
        {
            foreach (var (name, url) in (trial % 2 == 0 ? variants : variants.Reverse()))
            {
                var timer = Stopwatch.StartNew();
                using var response = await customer.GetAsync(url);
                response.EnsureSuccessStatusCode();
                var body = await response.Content.ReadAsByteArrayAsync();
                timer.Stop();
                using var json = JsonDocument.Parse(body);
                var root = json.RootElement;
                var count = name == "Legacy100" ? root.GetArrayLength() : root.GetProperty("items").GetArrayLength();
                if (count != (name == "Legacy100" ? 100 : 25) ||
                    (name != "Legacy100" && root.GetProperty("totalCount").GetInt64() != rowCount))
                    throw new Exception("Unexpected history benchmark response.");
                if (trial >= 0) { samples[name].Add(timer.Elapsed.TotalMilliseconds); sizes[name] = body.Length; }
            }
        }
        foreach (var (name, _) in variants)
            Console.WriteLine("HISTORY_BENCHMARK " + JsonSerializer.Serialize(new
            {
                Route = name, Rows = rowCount, Samples = samples[name].Count,
                MedianMs = Math.Round(samples[name].Order().ElementAt(4), 2),
                MinMs = Math.Round(samples[name].Min(), 2), MaxMs = Math.Round(samples[name].Max(), 2), JsonBytes = sizes[name]
            }));

        await using (var sql = new NpgsqlConnection(connectionString))
        {
            await sql.OpenAsync();
            await using var explain = new NpgsqlCommand("""
                EXPLAIN (ANALYZE, BUFFERS) SELECT "Id", "MeasuredAt" FROM "Measurements"
                WHERE "UnitId" = @unit ORDER BY "MeasuredAt" DESC, "Id" DESC LIMIT 25
                """, sql);
            explain.Parameters.AddWithValue("unit", unit.Id);
            await using var reader = await explain.ExecuteReaderAsync();
            while (await reader.ReadAsync()) Console.WriteLine("HISTORY_PLAN " + reader.GetString(0));
        }

        var directTimer = Stopwatch.StartNew();
        using var direct = await customer.GetAsync(path + "/export?timeZone=UTC", HttpCompletionOption.ResponseHeadersRead);
        var directResult = await ReadCsvAsync(direct);
        directTimer.Stop();
        await using var frontend = await StartProxyAsync(apiUrl);
        using var browser = new HttpClient { BaseAddress = new Uri(frontend.Urls.Single()) };
        using var lease = frontend.Services.GetRequiredService<MeasurementDownloadService>().Create(unit.Id, "UTC", customer.DefaultRequestHeaders.Authorization!.Parameter!);
        using var request = DownloadRequest(lease.Key);
        var proxyTimer = Stopwatch.StartNew();
        using var proxied = await browser.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        var proxyResult = await ReadCsvAsync(proxied);
        proxyTimer.Stop();
        if (!await lease.Completion || directResult != proxyResult || directResult.Lines != rowCount + 1)
            throw new Exception("Large CSV lost rows or bytes through the download proxy.");
        Console.WriteLine("HISTORY_EXPORT " + JsonSerializer.Serialize(new
        {
            Rows = rowCount, directResult.Bytes, directResult.Lines, DirectMs = Math.Round(directTimer.Elapsed.TotalMilliseconds, 2),
            ProxyMs = Math.Round(proxyTimer.Elapsed.TotalMilliseconds, 2), ExactByteMatch = true
        }));
        // A cancelled reader must not leave the database blocked or modify rows.
        using (var cancel = new CancellationTokenSource())
        using (var interrupted = await customer.GetAsync(path + "/export?timeZone=UTC", HttpCompletionOption.ResponseHeadersRead, cancel.Token))
        {
            await using var stream = await interrupted.Content.ReadAsStreamAsync(cancel.Token);
            _ = await stream.ReadAsync(new byte[1024], cancel.Token);
            cancel.Cancel();
        }
        var afterCancel = await customer.GetFromJsonAsync<Backend.DTOs.Measurements.MeasurementPageDto>(path + "/page");
        if (afterCancel?.TotalCount != rowCount) throw new Exception("History changed after download cancellation.");
        Console.WriteLine("PASS: cancelled CSV reader leaves all historical rows intact");
        await frontend.StopAsync();
    }

    private static async Task<(long Bytes, long Lines, string Hash)> ReadCsvAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentType?.MediaType != "text/csv" ||
            response.Content.Headers.ContentDisposition?.DispositionType != "attachment") throw new Exception("Not a CSV attachment.");
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        long bytes = 0, lines = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            bytes += read;
            for (var i = 0; i < read; i++) if (buffer[i] == 10) lines++;
        }
        return (bytes, lines, Convert.ToHexString(hash.GetHashAndReset()));
    }
}
