using HQ;
using System.Net;
using System.Text;
using System.Text.Json;

internal static class AzureBillingTests
{
    static readonly Guid Id = Guid.Parse("7467b031-41b6-4b0a-a810-b4eb097787b8");

    sealed class Responses(params HttpResponseMessage[] queue) : HttpMessageHandler
    {
        public readonly List<(HttpMethod Method, Uri Uri, string Body)> Requests = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Headers.Authorization?.ToString() != "Bearer test" || request.RequestUri?.Host != "management.azure.com" ||
                request.Headers.GetValues("ClientType").Single() != "Winkdeck")
                throw new Exception("Unexpected Azure request");
            var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
            Requests.Add((request.Method, request.RequestUri, body));
            return queue[Requests.Count - 1];
        }
    }
    static HttpResponseMessage Json(string s) => new(HttpStatusCode.OK) { Content = new StringContent(s, Encoding.UTF8, "application/json") };

    public static async Task Verify(Action<bool, string> check)
    {
        const string usage = """
            {"properties":{"columns":[{"name":"Currency"},{"name":"UsageDate"},{"name":"PreTaxCost"}],
            "rows":[["USD",20261130,500],["USD",20261231,83.75],["USD",20270101,3.105],
            ["USD",20270101,2.025],["USD",20270103,-0.50],["USD",20270104,7]]}}
            """;
        const string invoices = """
            {"value":[
                {"id":"a","properties":{"invoicePeriodEndDate":"2026-12-31T00:00:00Z","invoiceDate":"2027-01-02",
                "status":"Paid","totalAmount":{"currency":"USD","value":90},"amountDue":{"currency":"USD","value":0}}},
                {"id":"b","properties":{"invoicePeriodEndDate":"2026-12-31","billedAmount":{"currency":"USD","value":0.46}}},
                {"id":"a","properties":{"invoicePeriodEndDate":"2026-12-31","totalAmount":{"currency":"USD","value":90}}},
                {"id":"c","properties":{"invoicePeriodEndDate":"2026-12-20","status":"Void","totalAmount":{"currency":"USD","value":1000}}},
                {"id":"d","properties":{"invoicePeriodEndDate":"2026-11-30","totalAmount":{"currency":"USD","value":1000}}},
                {"id":"e","properties":{"invoicePeriodEndDate":"2026-12-31","subscriptionId":"00000000-0000-0000-0000-000000000001",
                 "totalAmount":{"currency":"USD","value":1000}}}]}
            """;
        var http = new Responses(Json($$"""
            {"value":[{"subscriptionId":"{{Id}}","displayName":"Dev","state":"Enabled"},
            {"subscriptionId":"00000000-0000-0000-0000-000000000001","displayName":"Old","state":"Disabled"}]}
            """), Json(usage), Json(invoices), Json(usage), new(HttpStatusCode.Forbidden),
            new(HttpStatusCode.NoContent), Json(invoices), Json(usage.Replace("USD\",20270103", "CAD\",20270103")),
            Json("""{"value":[],"nextLink":"https://example.com/subscriptions"}"""));
        using var client = new HttpClient(http);
        var api = new AzureBilling(client, "test");
        var today = new DateOnly(2027, 1, 3);
        var available = await api.Subscriptions(default);
        check(available.Length == 2 && available[0] == new AzureSubscription(Id, "Dev") &&
            available[1].Label == "Old (Disabled)", "show limited subscriptions with their status");
        await VerifyDirectories(check);
        await VerifyProjects(check);
        await VerifyRefresh(check, usage, invoices);
        var bill = await api.Read(Id, today, default);
        check(bill.Current?.ToString() == "$4.63" && bill.Previous?.ToString() == "$90.46" && bill.Invoiced,
            "Azure exact daily cost and paid bills by service period");
        check(bill.Daily.Length == 31 && bill.Daily[0] == 5.13m && bill.Daily[1] == null && bill.Daily[2] == -.50m,
            "daily charges, credits and missing reports");
        var request = http.Requests[1];
        var period = JsonSerializer.Deserialize<JsonElement>(request.Body).GetProperty("timePeriod");
        check(request.Method == HttpMethod.Post && request.Uri.AbsolutePath.Contains(Id.ToString()) &&
            period.GetProperty("from").GetString() == "2026-12-01T00:00:00Z" && period.GetProperty("to").GetString() == "2027-01-03T23:59:59Z" &&
            http.Requests[2].Uri.Query.Contains("periodStartDate=2026-12-01"), "UTC month boundaries and billing scope");
        var partial = await api.Read(Id, today, default);
        check(partial.Current == bill.Current && partial.Previous?.Amount == 83.75m && !partial.Invoiced,
            "invoice permission independent from usage access");
        var empty = await api.Read(Id, today, default);
        check(empty.Current == null && empty.Previous == bill.Previous && empty.Invoiced, "pending cost with a valid invoice");
        try { await api.Read(Id, today, default); throw new Exception("Mixed currencies summed"); }
        catch (InvalidDataException) { }
        try { await api.Subscriptions(default); throw new Exception("External continuation accepted"); }
        catch (InvalidDataException) { }
        check(new AzureMoney(50m, "CAD").ToString() == "CAD 50.00", "non-USD currency is explicit");
        var old = new Preferences { Tiles = Enumerable.Range(0, 7).Select(i => new Tile { Position = 6 - i, Enabled = i != 1 }).ToArray() };
        old.Tiles[3].W = 524; old.Tiles[3].SetW = 125;
        var adjusted = Preferences.Normalize(old);
        check(Layout.Order(adjusted.Tiles).SequenceEqual(new[] { 6, 5, 4, 3, 2, 1, 0, 7, 8 }) && adjusted.Tiles[Layout.Azure].Enabled &&
            !adjusted.Tiles[1].Enabled && adjusted.Tiles[3].W == 524, "Azure appends to a saved seven-card order");
    }

    static async Task VerifyRefresh(Action<bool, string> check, string usage, string invoices)
    {
        var now = new DateTimeOffset(2027, 1, 3, 12, 0, 0, TimeSpan.Zero);
        var date = DateOnly.FromDateTime(now.UtcDateTime);
        var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        limited.Headers.RetryAfter = new(TimeSpan.FromSeconds(12));
        limited.Headers.Add("x-ms-ratelimit-microsoft.costmanagement-qpu-retry-after", "20");
        limited.Headers.Add("X-MS-RATELIMIT-MICROSOFT.COSTMANAGEMENT-CLIENTTYPE-RETRY-AFTER", "71");
        limited.Headers.Add("x-ms-ratelimit-microsoft.costmanagement-entity-retry-after", "bad");
        var unavailable = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        unavailable.Headers.Date = now;
        unavailable.Headers.RetryAfter = new(now.AddSeconds(55));
        check(AzureThrottle.RetryDelay(unavailable, now.AddMinutes(-10)) == TimeSpan.FromSeconds(55),
            "HTTP date uses the server clock");
        unavailable.Headers.Add("x-ms-retry-after-ms", "60250");
        check(AzureThrottle.RetryDelay(unavailable, now) == TimeSpan.FromMilliseconds(60250),
            "millisecond retry delay takes precedence over shorter HTTP date");
        var invoiceLimit = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        invoiceLimit.Headers.Add("x-ms-ratelimit-microsoft.consumption-retry-after", "45");
        var http = new Responses(limited, Json(usage), invoiceLimit, Json(invoices), unavailable);
        using var client = new HttpClient(http);
        var api = new AzureBilling(client, "test");
        var state = new AzureRefresh();
        check(state.ShouldRead(now), "cold start fetches Azure immediately");
        try { await api.Read(Id, date, default); throw new Exception("Query throttle swallowed"); }
        catch (AzureThrottle ex) { state = state.Pause(ex, now); }
        check(http.Requests.Count == 1 && state.WaitMilliseconds(now) == 71000 &&
            !state.ShouldRead(now.AddSeconds(70), true) && state.ShouldRead(now.AddSeconds(71)),
            "longest Azure retry header wins over manual refresh and ordinary schedule");
        now = now.AddSeconds(71);
        try { await api.Read(Id, date, default); throw new Exception("Invoice throttle swallowed"); }
        catch (AzureThrottle ex) { state = state.Pause(ex, now); }
        check(state.WaitMilliseconds(now) == 45000 && state.Statement?.Current?.Amount == 4.63m &&
            state.PendingInvoice(now.AddHours(4)) == null, "keep new usage when invoice is throttled");
        var done = await api.Read(Id, date, default, state.PendingInvoice(now.AddSeconds(45)));
        check(done.Invoiced && http.Requests.Count == 4 && http.Requests[3].Method == HttpMethod.Get,
            "invoice-only retry skips the cost query");
        try { await api.Discover(Id, (_, _) => throw new Exception(), default); throw new Exception("Discovery throttle swallowed"); }
        catch (AzureThrottle ex) { check(ex.Delay == TimeSpan.FromMilliseconds(60250), "directory throttle reaches scheduler"); }

        state = new(done, now);
        check(state.WaitMilliseconds(now) == 14400000 && !state.ShouldRead(now.AddHours(3)) &&
            state.ShouldRead(now.AddHours(4)) && state.ShouldRead(now, true), "four-hour cadence and manual refresh");
        var end = new DateTimeOffset(2027, 1, 31, 23, 58, 0, TimeSpan.Zero);
        state = new(done, end);
        check(state.WaitMilliseconds(end) == 120000 && state.ShouldRead(end.AddMinutes(2)), "UTC month rollover");
        state = state.Pause(new(HttpStatusCode.TooManyRequests, TimeSpan.FromMinutes(5)), end);
        check(state.WaitMilliseconds(end) == 300000 && !state.ShouldRead(end.AddMinutes(2)),
            "month rollover cannot override a server cooldown");
        var fallback = new AzureThrottle(HttpStatusCode.TooManyRequests, null);
        state = new AzureRefresh(done, now).Pause(fallback, now);
        check(state.WaitMilliseconds(now) == 60000 &&
            state.Pause(fallback, now).WaitMilliseconds(now) == 120000 && state.Statement == done,
            "missing header backs off without losing the statement");
        if (!OperatingSystem.IsWindows()) return;
        var prefs = new Preferences { AzureAccount = "selected", AzureSubscription = Id, AzureTenant = Guid.NewGuid() };
        state.Store(prefs);
        var restored = AzureRefresh.Restore(prefs);
        check(restored.Statement?.Daily[0] == 5.13m && restored.Statement.Previous == done.Previous &&
            restored.Updated == now && restored.RetryAt == state.RetryAt && !restored.ShouldRead(now, true) &&
            !prefs.AzureCache!.Contains("Daily"), "Windows protected Azure data and cooldown survive restart");
        var tenant = prefs.AzureTenant;
        prefs.AzureTenant = Guid.NewGuid();
        check(AzureRefresh.Restore(prefs).Statement == null, "ignore a different directory");
        prefs.AzureTenant = tenant; prefs.AzureSubscription = Guid.NewGuid();
        check(AzureRefresh.Restore(prefs).Statement == null, "ignore a different subscription");
        prefs.AzureSubscription = Id; prefs.AzureAccount = "different";
        check(AzureRefresh.Restore(prefs).Statement == null, "ignore a different account");
        prefs.AzureCache = "damaged";
        check(AzureRefresh.Restore(prefs).ShouldRead(now), "damaged cache falls back to a fresh read");
        prefs.AzureAccount = "";
        state.Store(prefs);
        check(prefs.AzureCache == null, "disconnect removes the saved billing cache");
    }

    static async Task VerifyProjects(Action<bool, string> check)
    {
        const string first = """
            {"properties":{"columns":[{"name":"PreTaxCost"},{"name":"UsageDate"},{"name":"ResourceGroup"},{"name":"TagKey"},{"name":"TagValue"},{"name":"Currency"}],
            "rows":[[12,20261225,"previous","Project","Previous","USD"],[3,20270101,"dev","Project","Studio","USD"],
            [2,20270101,"infra","Project","","USD"],[0.5,20270101,"prod","Project","studio","USD"]],
            "nextLink":"?page=2"}}
            """;
        const string last = """
            {"properties":{"columns":[{"name":"ResourceGroupName"},{"name":"UsageDate"},{"name":"Cost"},{"name":"Currency"}],
            "rows":[["infra",20270101,0.2,"USD"],[null,20270101,-0.50,"USD"],["infra",20270102,1.3,"USD"]]}}
            """;
        var source = new Responses(Json(first), Json(last), new(HttpStatusCode.Forbidden),
            new(HttpStatusCode.BadRequest), Json(last), new(HttpStatusCode.NoContent));
        using var client = new HttpClient(source);
        var api = new AzureBilling(client, "test");
        var bill = await api.Read(Id, new(2027,1,2), default);
        var group = JsonSerializer.Deserialize<JsonElement>(source.Requests[0].Body).GetProperty("dataset").GetProperty("grouping");
        check(group[0].GetProperty("name").GetString()=="ResourceGroup" && group[1].GetProperty("name").GetString()=="Project" &&
            group[1].GetProperty("type").GetString()=="TagKey", "request project tags and resource groups together");
        check(bill.Projects.Length == 3 && bill.Projects.Single(x=>x.Name=="Studio").Daily[0] == 3.5m &&
            bill.Projects.Single(x=>x.Name=="infra").Daily[0] == 2.2m && bill.Projects.Single(x=>x.Name=="Unassigned").Daily[0]==-.50m,
            "project tag wins, missing tags use groups, matching tags and pages combine");
        check(bill.Current?.Amount==6.50m && bill.Previous?.Amount==12 &&
            bill.Daily.Select((d,i) => bill.Projects.Sum(p=>p.Daily[i]) == (d??0)).All(equal => equal),
            "project stacks reconcile with daily and monthly cost including credits");
        var fallback = await api.Read(Id, new(2027,1,2), default);
        check(fallback.Projects.Length == 2 && fallback.Current?.Amount == 1 &&
            !source.Requests[4].Body.Contains("TagKey") && source.Requests[4].Body.Contains("ResourceGroup"),
            "unsupported tags retry with resource group alone");
    }

    static async Task VerifyDirectories(Action<bool, string> check)
    {
        var personal = Guid.NewGuid();
        var tenant = Guid.NewGuid();
        var locked = Guid.NewGuid();
        var home = new Responses(Json($$"""
            {"value":[{"tenantId":"{{personal}}","displayName":"Personal"},{"tenantId":"{{tenant}}","displayName":"Default Directory"}],
            "nextLink":"https://management.azure.com/tenants?page=2"}
            """), Json($$"""
            {"value":[{"tenantId":"{{locked}}","displayName":"Additional verification"},{"tenantId":"{{tenant}}","displayName":"Default Directory"}]}
            """), Json("""{"value":[]}"""));
        var benefit = new Responses(Json($$"""
            {"value":[{"subscriptionId":"{{Id}}","displayName":"Visual Studio Enterprise","state":"Enabled"},
            {"subscriptionId":"00000000-0000-0000-0000-000000000001","displayName":"Removed","state":"Deleted"},
            {"subscriptionId":"00000000-0000-0000-0000-000000000002","displayName":"Another","state":"Warned"}]}
            """));
        using var first = new HttpClient(home);
        using var second = new HttpClient(benefit);
        var portal = new AzureBilling(first, "test");
        var catalog = await portal.Discover(personal, (directory, _) =>
        {
            if (directory == personal) throw new Exception("Repeated home sign-in");
            return Task.FromResult(directory == tenant ? new AzureBilling(second, "test") : null);
        }, default);
        check(catalog.Subscriptions.Length == 2 && catalog.Subscriptions[0].Id == Id &&
            catalog.Subscriptions[0].Directory?.Id == tenant && catalog.Subscriptions[1].Label == "Another (Warned)",
            "find a sponsored subscription in a second directory when personal sign-in has none");
        check(catalog.NeedsSignIn.Single().Id == locked && !catalog.Partial && benefit.Requests.Count == 1 &&
            home.Requests[0].Uri.AbsolutePath == "/tenants", "directory pagination, additional sign-in and deduplication");
        using var limited = new HttpClient(new Responses(new(HttpStatusCode.Forbidden), Json($$"""
            {"value":[{"subscriptionId":"{{Id}}","displayName":"Home","state":"Enabled"}]}
            """)));
        var partial = await new AzureBilling(limited, "test").Discover(personal, (_, _) => throw new Exception(), default);
        check(partial.Partial && partial.Subscriptions.Single().Id == Id, "directory list unavailable keeps home results");
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        try { await portal.Discover(personal, (_, _) => throw new Exception(), stop.Token); throw new Exception("Canceled search"); }
        catch (OperationCanceledException) { }
    }
}
