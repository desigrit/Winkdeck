using System.Net;
using System.Text.Json;
using HQ;

internal static class GarminTests
{
    sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2028, 3, 4, 1, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.CreateCustomTimeZone("Test", TimeSpan.FromHours(-8), "Test", "Test");
    }

    sealed class Handler(params HttpResponseMessage[] responses) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken ct)
        {
            Requests.Add(message);
            return Task.FromResult(responses[Requests.Count - 1]);
        }
    }

    static HttpResponseMessage Reply(string text, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(text) };

    public static async Task Verify(Action<bool, string> check)
    {
        var clock = new Clock();
        var feb = new DateOnly(2028, 2, 12);
        var mar = feb.AddMonths(1);
        var first = Enumerable.Range(1, 50).Select(id => new { activityId = id, startTimeLocal = "2028-02-29 23:15:00" });
        var handler = new Handler(Reply("token1\n"), Reply(JsonSerializer.Serialize(first)),
            Reply("""
            [{"activityId":50,"startTimeLocal":"2028-02-29 23:15:00"},
             {"activityId":51,"startTimeLocal":"2028-02-01T00:15:00","startTimeGMT":"2028-01-31 16:15:00","activityName":"private"},
             {"activityId":54,"startTimeLocal":"2028-03-01 00:01:00"}]
            """), Reply("[]"), Reply("token2"), Reply("[]"));
        var api = new Garmin("test", new(handler), clock);
        var month = await api.ReadMonth(feb, default);
        var r = handler.Requests;
        check(r[0].Method == HttpMethod.Post && r[0].RequestUri!.AbsolutePath ==
            "/personalapitoken-service/personal-api/personal-api-key/token" &&
            r[0].Headers.Authorization!.ToString() == "ApiKey test", "Garmin key exchange");
        check(r.All(m => m.RequestUri!.GetLeftPart(UriPartial.Authority) == "https://personal.connectapi.garmin.com" &&
            m.Headers.Accept.ToString() == "*/*") && r.Skip(1).All(m => m.Method == HttpMethod.Get &&
            m.Headers.Authorization!.ToString() == "Bearer token1" && m.RequestUri!.AbsolutePath ==
            "/activitylist-service/activities/search/activities"), "only bearer on Garmin reads");
        check(r[2].RequestUri!.Query == "?start=50&limit=50&startDate=2028-02-01&endDate=2028-02-29&excludeChildren=true",
            "leap month, pagination and multisport exclusion");
        check(month.Month.Day == 1 && month.Days.Length == 2 && month.Activities == 51 &&
            month.Days[0] == new WorkoutDay(new(2028, 2, 1), 1) && month.Days[1].Activities == 50 &&
            !JsonSerializer.Serialize(month).Contains("private"), "local dates, distinct IDs, chronological days and no names");
        check((await api.ReadMonth(mar, default)).Days.Length == 0 && r.Count == 4 &&
            r[3].RequestUri!.Query.Contains("endDate=2028-03-03"), "empty current month and cached bearer, local day");
        clock.Now = clock.Now.AddHours(23);
        await api.ReadMonth(mar, default);
        check(r.Count == 6 && r[5].Headers.Authorization!.Parameter == "token2", "renew before bearer expiry");

        var denied = new Handler(Reply("one"), Reply("", HttpStatusCode.Unauthorized), Reply("two"),
            Reply("private diagnostic", HttpStatusCode.Unauthorized));
        try { await new Garmin("test", new(denied), clock).ReadMonth(feb, default); check(false, "expected unauthorized"); }
        catch (HttpRequestException e)
        {
            check(e.StatusCode == HttpStatusCode.Unauthorized && denied.Requests.Count == 4 &&
                !e.ToString().Contains("private diagnostic"), "retry bearer once without leaking response");
        }
        var busy = Reply("""{"retryInSeconds":120}""", HttpStatusCode.TooManyRequests);
        busy.Headers.RetryAfter = new(TimeSpan.FromSeconds(90));
        var limited = new Handler(Reply("token"), busy, Reply("[]"));
        api = new Garmin("test", new(limited), clock);
        for (int i = 0; i < 2; i++)
        {
            try { await api.ReadMonth(feb, default); check(false, "expected throttle"); }
            catch (GarminThrottle e) { check(e.RetryAt == clock.Now.AddMinutes(2) && limited.Requests.Count == 2, "honor Garmin cooldown"); }
        }
        clock.Now = clock.Now.AddMinutes(2);
        await api.ReadMonth(feb, default);
        check(limited.Requests.Count == 3, "resume after cooldown");
        foreach (string invalid in new[] { "{}", """[{"activityId":1}]""", """[{"activityId":1,"startTimeLocal":"bad"}]""", JsonSerializer.Serialize(first) })
        {
            var malformed = new Handler(Reply("token"), Reply(JsonSerializer.Serialize(first)), Reply(invalid));
            try { await new Garmin("test", new(malformed), clock).ReadMonth(feb, default); check(false, "partial month"); }
            catch (InvalidDataException) { check(malformed.Requests.Count == 3, "reject malformed or repeating page"); }
        }
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try { await api.ReadMonth(feb, cancel.Token); check(false, "expected cancellation"); }
        catch (OperationCanceledException) { check(limited.Requests.Count == 3, "cancel before first request"); }
        string folder = Directory.CreateTempSubdirectory("winkdeck-garmin-").FullName;
        var store = new GarminKeyStore(folder);
        try
        {
            store.Save("sample test credential");
            check(store.Read() == "sample test credential" && !File.ReadAllText(Path.Combine(folder, "Garmin.key"))
                .Contains("sample test credential"), "Windows user protection");
            store.Save("new value");
            check(store.Read() == "new value" && Directory.GetFiles(folder).Length == 1, "atomic Garmin key rotation");
            store.Remove();
            check(!store.Exists, "disconnect Garmin");
        }
        finally { store.Remove(); Directory.Delete(folder); }
    }
}
