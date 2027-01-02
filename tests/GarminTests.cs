using System.Net;
using System.Text.Json;
using HQ;
using System.IO.Compression;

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
            month.Days[0].Date == new DateOnly(2028, 2, 1) && month.Days[0].Sessions.Single().Name == "private" &&
            month.Days[1].Activities == 50 &&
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
        await VerifyWorkout(check, clock);
    }

    static async Task VerifyWorkout(Action<bool,string> check, Clock clock)
    {
        var date = new DateOnly(2028, 2, 29);
        var daily = new Handler(Reply("example"), Reply("""
            {"data":[{"calendarDate":"2028-02-28","movement":{"steps":712}},
            {"calendarDate":"2028-02-29","movement":{"steps":{"value":5231}},
            "heartRate":{"restingValue":60},"stress":{"avgLevel":0}}]}
            """), Reply("""[{"calendarDate":"2028-02-29","sleepScores":{"overall":{"value":84}}}]"""),
            Reply("""
            {"previousDateWeight":{"weight":78000},"dailyWeightSummaries":[
            {"summaryDate":"2028-02-29","allWeightMetrics":[{"weight":73500,"timestampGMT":200},{"weight":73600,"timestampGMT":100}]}]}
            """), Reply("""{"fitnessAge":39.5}"""),
            Reply("""{"data":[{"calendarDate":"2028-02-29","movement":{"steps":0},"stress":{"avgLevel":-1}}]}"""),
            Reply("",HttpStatusCode.NotFound), Reply("""{"dailyWeightSummaries":[],"previousDateWeight":{"weight":75000}}"""),
            Reply("", HttpStatusCode.ServiceUnavailable));
        var api = new Garmin("sample", new(daily), clock);
        check(await api.ReadDay(date,default) == new DayStats(5231,73.5,60,84,0,39.5), "six daily readings with latest weight in kg");
        check(await api.ReadDay(date,default) == new DayStats(0,null,null,null,null,null,true), "missing, partial and zero readings are distinct");
        check(daily.Requests.Skip(1).All(m => m.RequestUri!.AbsoluteUri.Contains("2028-02-29") &&
            m.Headers.Authorization!.Scheme == "Bearer"), "daily calls scoped to selected date");

        var fit = TestFit();
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory,ZipArchiveMode.Create,true))
        {
            using var f = zip.CreateEntry("run.fit").Open();
            f.Write(fit);
        }
        var mock = new Handler(Reply("auth"), Reply("""
            [{"activityId":34,"startTimeLocal":"2028-02-29 11:48:00","activityName":"Ride","duration":2280,
              "averageHR":115,"maxHR":151,"calories":254,"elapsedDuration":2435},
             {"activityId":19,"startTimeLocal":"2028-02-29 08:15:00","activityType":{"typeKey":"indoor_walk"}}]
            """), new HttpResponseMessage { Content = new ByteArrayContent(memory.ToArray()) });
        api = new Garmin("sample", new(mock), clock);
        var month = await api.ReadMonth(date,default);
        var sessions = month.Days.Single().Sessions;
        check(sessions[0].Name == "Indoor Walk" && sessions[1] is { Name: "Ride", Average:115,Peak:151,Calories:254,
            Duration:2280,Elapsed:2435 } && mock.Requests.Count == 2, "sort sessions and defer FIT download");
        var trace = await api.ReadPulse(sessions[1],default);
        check(trace.SequenceEqual(new Pulse[] {new(0,105),new(3,151),new(9,120)}) &&
            mock.Requests.Last().RequestUri!.AbsolutePath == "/download-service/files/activity/34",
            "selected activity, compressed time rollover, developer field, invalid HR and big-endian records");
        fit[14] ^= 1;
        foreach (byte[] invalid in new[] { fit, fit[..20], Array.Empty<byte>() })
        {
            try { FitPulse.Decode(invalid,null,default); check(false,"corrupt FIT accepted"); }
            catch (InvalidDataException) { check(true, "discard corrupt FIT"); }
        }
    }

    static byte[] TestFit()
    {
        byte[] messages = [
            0x60,0,0,20,0,2, 253,4,0x86, 3,1,2, 1,0,2,0,
            0, 30,0,0,0,105,0,0,
            0x81,151,0,0,
            0, 38,0,0,0,255,0,0,
            0x41,0,1,0,20,2, 3,1,2,253,4,0x86,
            1,120,0,0,0,39
        ];
        byte[] file = [12,16,0,0,(byte)messages.Length,0,0,0,46,70,73,84,..messages,0,0];
        int crc=0;
        foreach (byte b in file[..^2])
        {
            crc ^= b;
            for (int i=0;i<8;i++) crc = (crc>>1) ^ ((crc&1)*0xa001);
        }
        file[^2]=(byte)crc; file[^1]=(byte)(crc>>8);
        return file;
    }
}
