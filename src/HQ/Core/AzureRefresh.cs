using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HQ;

internal sealed class AzureThrottle(HttpStatusCode status, TimeSpan? delay)
    : HttpRequestException("Azure requested a pause.", null, status)
{
    public TimeSpan? Delay { get; } = delay;
    public AzureStatement? Costs { get; set; }

    // A single response can have separate limits for the scope, client and
    // tenant. Wait for all of them, even if a shorter Retry-After is present.
    public static TimeSpan? RetryDelay(HttpResponseMessage response, DateTimeOffset now)
    {
        var headers = response.Headers;
        var retry = headers.RetryAfter;
        var longest = retry?.Delta ?? (retry?.Date - (headers.Date ?? now)) ?? TimeSpan.Zero;
        foreach (var (name, values) in headers)
        {
            bool ms = name.Equals("x-ms-retry-after-ms", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("retry-after-ms", StringComparison.OrdinalIgnoreCase);
            if (!ms && !(name.StartsWith("x-ms-ratelimit-", StringComparison.OrdinalIgnoreCase) &&
                name.EndsWith("-retry-after", StringComparison.OrdinalIgnoreCase))) continue;
            foreach (string value in values)
            {
                if (!double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n))
                    continue;
                double seconds = ms ? n / 1000 : n;
                if (seconds > longest.TotalSeconds && seconds < (DateTimeOffset.MaxValue - now).TotalSeconds)
                    longest = TimeSpan.FromSeconds(seconds);
            }
        }
        return longest > TimeSpan.Zero ? longest : null;
    }
}

internal sealed record AzureRefresh(AzureStatement? Statement = null, DateTimeOffset? Updated = null,
    DateTimeOffset? RetryAt = null, int Failures = 0, bool InvoiceOnly = false)
{
    static readonly TimeSpan Period = TimeSpan.FromHours(4);

    static DateTimeOffset Next(DateTimeOffset date)
    {
        var utc = date.UtcDateTime;
        var boundary = new DateTimeOffset(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(1);
        return boundary - date < Period ? boundary : date + Period;
    }

    public bool ShouldRead(DateTimeOffset now, bool manual = false) =>
        RetryAt is { } retry ? now >= retry : manual || Updated == null || now >= Next(Updated.Value);

    public int WaitMilliseconds(DateTimeOffset now)
    {
        var due = RetryAt ?? (Updated is { } updated ? Next(updated) : Next(now));
        if (due <= now && RetryAt == null) due = Next(now);
        return (int)Math.Clamp(Math.Ceiling((due - now).TotalMilliseconds), 1000, int.MaxValue);
    }

    public AzureStatement? PendingInvoice(DateTimeOffset now) =>
        InvoiceOnly && Updated is { } updated && now < Next(updated) ? Statement : null;

    public AzureRefresh Pause(AzureThrottle error, DateTimeOffset now)
    {
        var delay = error.Delay ?? TimeSpan.FromMinutes(Math.Min(240, 1 << Math.Min(Failures, 8)));
        var costs = error.Costs;
        if (costs != null && Statement is { Invoiced: true } old && old.Month == costs.Month)
            costs = costs with { Previous = old.Previous, Invoiced = true };
        bool pending = PendingInvoice(now) != null;
        return new(costs ?? Statement, costs == null || pending ? Updated : now,
            now + delay, Math.Min(8, Failures + 1), costs != null || pending);
    }

    // Windows protects the graph, project names and retry deadline together.
    // Any change to the saved sign-in, directory or subscription invalidates it.
    static byte[] Scope(Preferences p) =>
        Encoding.UTF8.GetBytes($"Winkdeck.Azure.v1|{p.AzureAccount}|{p.AzureTenant:D}|{p.AzureSubscription:D}");

    public void Store(Preferences p)
    {
        try
        {
            p.AzureCache = p.AzureAccount.Length == 0 || (Statement == null && RetryAt == null)
                ? null : Preferences.Protect(JsonSerializer.Serialize(this), Scope(p));
        }
        catch (CryptographicException) { p.AzureCache = null; }
    }

    public static AzureRefresh Restore(Preferences p)
    {
        if (p.AzureAccount.Length == 0 || string.IsNullOrEmpty(p.AzureCache)) return new();
        var json = Preferences.Reveal(p.AzureCache, Scope(p));
        if (json.Length == 0) return new();
        try
        {
            var saved = JsonSerializer.Deserialize<AzureRefresh>(json);
            if (saved == null || (saved.Statement == null) != (saved.Updated == null)) return new();
            if (saved.Statement is { } s && (p.AzureSubscription == Guid.Empty || s.Month.Day != 1 ||
                s.Daily?.Length != DateTime.DaysInMonth(s.Month.Year, s.Month.Month) ||
                s.Projects == null || s.Projects.Any(project => project?.Daily?.Length != s.Daily.Length) ||
                (s.Current == null && s.Daily.Any(d => d.HasValue)))) return new();
            return saved;
        }
        catch (JsonException) { return new(); }
    }
}
