using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HQ;

// Keep a minimal in-memory projection. Never log or cache the raw payload.
internal sealed record WorkoutDay(DateOnly Date, int Activities)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public GarminActivity[] Sessions { get; init; } = [];
}
internal sealed record WorkoutMonth(DateOnly Month, WorkoutDay[] Days)
{
    public int Activities => Days.Sum(d => d.Activities);
}

internal sealed class GarminKeyStore(string folder)
{
    static readonly byte[] Purpose = "Winkdeck.Garmin.v1"u8.ToArray();
    readonly string _file = Path.Combine(folder, "Garmin.key");
    public bool Exists => File.Exists(_file);

    public string Read()
    {
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(_file), Purpose, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public void Save(string key)
    {
        Directory.CreateDirectory(folder);
        string temp = _file + "." + Guid.NewGuid().ToString("N");
        byte[] bytes = Encoding.UTF8.GetBytes(key);
        try
        {
            File.WriteAllBytes(temp, ProtectedData.Protect(bytes, Purpose, DataProtectionScope.CurrentUser));
            File.Move(temp, _file, true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            File.Delete(temp);
        }
    }

    public void Remove() => File.Delete(_file);
}

internal sealed class GarminThrottle(DateTimeOffset retryAt)
    : HttpRequestException("Garmin requested a pause.", null, HttpStatusCode.TooManyRequests)
{
    public DateTimeOffset RetryAt { get; } = retryAt;
}

// One client per connected account. Tokens only live in memory. The only
// destinations are Garmin's Personal API token and activity search endpoints.
internal sealed partial class Garmin
{
    const string Root = "https://personal.connectapi.garmin.com";
    const string TokenUrl = Root + "/personalapitoken-service/personal-api/personal-api-key/token";
    const string SearchUrl = Root + "/activitylist-service/activities/search/activities";
    const int PageSize = 50;
    static readonly HttpClient Transport = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(25), MaxResponseContentBufferSize = 16 * 1024 * 1024
    };
    readonly HttpClient _http;
    readonly TimeProvider _clock;
    readonly string _key;
    readonly SemaphoreSlim _gate = new(1, 1);
    string? _bearer;
    DateTimeOffset _renew, _retryAt;

    internal Garmin(string key, HttpClient? http = null, TimeProvider? clock = null)
    {
        _key = key.Trim();
        if (_key.Length is 0 or > 4096 || _key.Any(c => c < '!' || c > '~'))
            throw new ArgumentException("Enter a Garmin Personal API key.");
        _http = http ?? Transport;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<WorkoutMonth> ReadMonth(DateOnly date, CancellationToken ct)
    {
        var month = new DateOnly(date.Year, date.Month, 1);
        var today = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
        if (month > today) throw new ArgumentOutOfRangeException(nameof(date));
        var end = new DateOnly(date.Year, date.Month, DateTime.DaysInMonth(date.Year, date.Month));
        if (end > today) end = today;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_clock.GetUtcNow() < _retryAt) throw new GarminThrottle(_retryAt);
            var seen = new HashSet<long>();
            var sessions = new SortedDictionary<DateOnly, List<GarminActivity>>();
            for (int offset = 0; offset < 5000;)
            {
                string url = FormattableString.Invariant(
                    $"{SearchUrl}?start={offset}&limit={PageSize}&startDate={month:yyyy-MM-dd}&endDate={end:yyyy-MM-dd}&excludeChildren=true");
                using var response = await Search(url, ct).ConfigureAwait(false);
                using var page = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
                int before = seen.Count;
                int size = AddPage(page.RootElement, month, end, seen, sessions);
                if (size < PageSize)
                    return new(month, sessions.Select(pair => new WorkoutDay(pair.Key, pair.Value.Count)
                        { Sessions = pair.Value.OrderBy(x => x.Start).ToArray() }).ToArray());
                if (seen.Count == before) break;
                offset += size;
            }
            throw new InvalidDataException("Incomplete Garmin activity list.");
        }
        finally { _gate.Release(); }
    }

    static int AddPage(JsonElement page, DateOnly month, DateOnly end, HashSet<long> seen,
        SortedDictionary<DateOnly, List<GarminActivity>> sessions)
    {
        if (page.ValueKind != JsonValueKind.Array) throw new InvalidDataException();
        foreach (var item in page.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("activityId", out var id) || id.ValueKind != JsonValueKind.Number ||
                !id.TryGetInt64(out long number) || number <= 0) throw new InvalidDataException();
            // Local start is the athlete's calendar day, even after a change of time zone.
            if (!item.TryGetProperty("startTimeLocal", out var start) || start.ValueKind != JsonValueKind.String ||
                start.GetString() is not { Length: >= 10 } text ||
                !DateOnly.TryParseExact(text.AsSpan(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var day)) throw new InvalidDataException();
            if (seen.Add(number) && day >= month && day <= end)
            {
                if (!sessions.TryGetValue(day, out var rows)) sessions[day] = rows = [];
                rows.Add(Activity(item, number));
            }
        }
        return page.GetArrayLength();
    }

    async Task<HttpResponseMessage> Search(string url, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            var now = _clock.GetUtcNow();
            if (_bearer == null || now >= _renew)
            {
                using var auth = await Send(HttpMethod.Post, TokenUrl, "ApiKey", _key, ct).ConfigureAwait(false);
                string value = (await auth.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Trim();
                if (value.Length is 0 or > 16384 || value.Any(c => c < '!' || c > '~'))
                    throw new InvalidDataException();
                _bearer = value;
                _renew = now.AddHours(23);
            }
            try { return await Send(HttpMethod.Get, url, "Bearer", _bearer, ct).ConfigureAwait(false); }
            catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Unauthorized)
            {
                _bearer = null;
                if (attempt != 0) throw;
            }
        }
    }

    async Task<HttpResponseMessage> Send(HttpMethod method, string url, string scheme, string value, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue(scheme, value);
        request.Headers.Accept.ParseAdd("*/*");
        var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.IsSuccessStatusCode) return response;
        using (response)
        {
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var now = _clock.GetUtcNow();
                var retry = response.Headers.RetryAfter;
                var delay = retry?.Delta ?? (retry?.Date - (response.Headers.Date ?? now)) ?? TimeSpan.FromMinutes(1);
                try
                {
                    using var reason = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
                    if (reason.RootElement.ValueKind == JsonValueKind.Object &&
                        reason.RootElement.TryGetProperty("retryInSeconds", out var seconds) &&
                        seconds.ValueKind == JsonValueKind.Number && seconds.TryGetInt32(out int n) && n > delay.TotalSeconds)
                        delay = TimeSpan.FromSeconds(n);
                }
                catch (JsonException) { }
                _retryAt = now.AddSeconds(Math.Max(1, delay.TotalSeconds));
                throw new GarminThrottle(_retryAt);
            }
            throw new HttpRequestException("Garmin request failed.", null, response.StatusCode);
        }
    }
}
