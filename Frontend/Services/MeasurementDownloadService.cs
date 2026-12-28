using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace Frontend.Services;

// Native downloads use a single-use, short-lived capability in a POST body.
// The backend JWT stays on the server and is revalidated by the export API.
public sealed class MeasurementDownloadService(IHttpClientFactory clients)
{
    public const string ClientName = "MeasurementDownload";
    private readonly ConcurrentDictionary<string, Download> pending = new();

    public sealed class Download : IDisposable
    {
        private readonly MeasurementDownloadService owner;
        private readonly CancellationTokenSource lifetime = new(TimeSpan.FromMinutes(10));
        private readonly CancellationTokenSource claimDeadline = new(TimeSpan.FromSeconds(30));
        private readonly CancellationTokenRegistration expiry;
        private readonly CancellationTokenRegistration claimExpiry;
        private int disposed;
        internal readonly TaskCompletionSource<bool> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Key { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        internal Guid UnitId { get; }
        internal string TimeZone { get; }
        internal string Token { get; }
        internal CancellationToken Cancellation { get; }
        public Task<bool> Completion => Result.Task;

        internal Download(MeasurementDownloadService owner, Guid unitId, string timeZone, string token)
        {
            this.owner = owner;
            UnitId = unitId;
            TimeZone = timeZone;
            Token = token;
            Cancellation = lifetime.Token;
            expiry = Cancellation.Register(() =>
            {
                owner.pending.TryRemove(Key, out _);
                Result.TrySetResult(false);
            });
            claimExpiry = claimDeadline.Token.Register(() => lifetime.Cancel());
        }

        internal void MarkClaimed() => claimDeadline.CancelAfter(Timeout.InfiniteTimeSpan);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            owner.pending.TryRemove(Key, out _);
            claimExpiry.Dispose();
            claimDeadline.Dispose();
            lifetime.Cancel();
            expiry.Dispose();
            lifetime.Dispose();
        }
    }

    public Download Create(Guid unitId, string timeZone, string token)
    {
        if (string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException("Sign in again before exporting.");
        var item = new Download(this, unitId, timeZone, token.Trim('"'));
        if (!pending.TryAdd(item.Key, item)) { item.Dispose(); throw new InvalidOperationException("Could not prepare download."); }
        return item;
    }

    public async Task ServeAsync(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        // This endpoint does not authorize by ambient cookies. An unguessable,
        // one-use ticket from the authenticated circuit is required in the body.
        if (!MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var mediaType) ||
            !string.Equals(mediaType.MediaType, "application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) ||
            context.Request.ContentLength > 128 ||
            context.Request.Headers["Sec-Fetch-Site"] == "cross-site")
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        // The native form has exactly one fixed-length hexadecimal field.
        // Bound the body even if a reverse proxy forwards it without length.
        var buffer = new byte[128];
        var size = 0;
        while (size < buffer.Length)
        {
            var read = await context.Request.Body.ReadAsync(buffer.AsMemory(size), context.RequestAborted);
            if (read == 0) break;
            size += read;
        }
        if (size != 71 || !buffer.AsSpan(0, 7).SequenceEqual("ticket="u8))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        var key = Encoding.ASCII.GetString(buffer, 7, 64);
        if (!pending.TryRemove(key, out var download))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var success = false;
        try
        {
            download.MarkClaimed();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, download.Cancellation);
            var ct = timeout.Token;
            ct.ThrowIfCancellationRequested();
            using var client = clients.CreateClient(ClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"api/units/{download.UnitId}/measurements/export?timeZone={Uri.EscapeDataString(download.TimeZone)}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", download.Token);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
            {
                context.Response.StatusCode = (int)response.StatusCode;
                return;
            }
            if (response.Content.Headers.ContentType?.MediaType != "text/csv" ||
                response.Content.Headers.ContentDisposition?.DispositionType != "attachment")
            {
                context.Response.StatusCode = StatusCodes.Status502BadGateway;
                return;
            }
            context.Response.ContentType = response.Content.Headers.ContentType.ToString();
            context.Response.Headers.ContentDisposition = response.Content.Headers.ContentDisposition.ToString();
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            await stream.CopyToAsync(context.Response.Body, 65536, ct);
            await context.Response.CompleteAsync();
            success = !ct.IsCancellationRequested;
        }
        catch (Exception)
        {
            if (context.Response.HasStarted) context.Abort();
            else context.Response.StatusCode = StatusCodes.Status502BadGateway;
        }
        finally { download.Result.TrySetResult(success); }
    }
}
