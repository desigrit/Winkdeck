using System.Globalization;
using System.Net;
using System.Text.Json;

namespace HQ;

internal sealed record GarminActivity(long Id, string Name, DateTime? Start, double? Duration, double? Elapsed,
    int? Calories, int? Average, int? Peak, uint? FitStart);
internal sealed record DayStats(int? Steps, double? Kilograms, int? Resting, int? Sleep, int? Stress,
    double? FitnessAge, bool Partial = false);
internal readonly record struct Pulse(int Second, int Bpm);

internal sealed partial class Garmin
{
    static JsonElement Field(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var field) ? field : default;
    static string? StringField(JsonElement value, string name) =>
        Field(value, name) is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;
    static double? Number(JsonElement value, string name) =>
        Field(value, name) is { ValueKind: JsonValueKind.Number } n && n.TryGetDouble(out double x)
        && x >= 0 && double.IsFinite(x) ? x : null;
    static int? Whole(JsonElement value, string name) =>
        Number(value, name) is { } n && n < int.MaxValue ? (int)Math.Round(n) : null;
    static JsonElement ForDate(JsonElement array, string date)
    {
        if (array.ValueKind == JsonValueKind.Array)
            foreach (var entry in array.EnumerateArray())
                if ((StringField(entry, "calendarDate") ?? StringField(entry, "summaryDate")) == date) return entry;
        return default;
    }
    static DateTime? TimeField(JsonElement row, string key) =>
        DateTime.TryParse(StringField(row, key), CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) ? dt : null;

    static GarminActivity Activity(JsonElement row, long id)
    {
        string? name = StringField(row, "activityName")?.Trim();
        if (string.IsNullOrEmpty(name))
            name = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(
                StringField(Field(row, "activityType"), "typeKey")?.Replace('_', ' ') ?? "Workout");
        var seconds = (TimeField(row, "startTimeGMT") - new DateTime(1989, 12, 31))?.TotalSeconds;
        return new(id, name, TimeField(row, "startTimeLocal"), Number(row, "duration"),
            Number(row, "elapsedDuration"), Whole(row, "calories"), Whole(row, "averageHR"),
            Whole(row, "maxHR"), seconds is >= 0 and < uint.MaxValue ? (uint)seconds : null);
    }

    // Four independent services can have different coverage for the same date.
    public async Task<DayStats> ReadDay(DateOnly date, CancellationToken ct)
    {
        string d = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        bool partial = false;
        async Task<JsonElement> Get(string path)
        {
            try
            {
                using var response = await Search(Root + path, ct).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.NoContent) return default;
                return JsonSerializer.Deserialize<JsonElement>(
                    await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
            }
            catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) { return default; }
            catch (HttpRequestException e) when (e.StatusCode is not (HttpStatusCode.Unauthorized or
                HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)) { partial = true; return default; }
            catch (JsonException) { partial = true; return default; }
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_clock.GetUtcNow() < _retryAt) throw new GarminThrottle(_retryAt);
            var summary = await Get($"/usersummary-service/v2/dailysummaries?startDate={d}&endDate={d}").ConfigureAwait(false);
            var day = ForDate(Field(summary, "data"), d);
            var sleep = await Get($"/sleep-service/sleep/dailySleepSummariesByDate?startDate={d}&endDate={d}").ConfigureAwait(false);
            var weight = await Get($"/weight-service/weight/range/{d}/{d}?includeAll=true").ConfigureAwait(false);
            var age = await Get($"/fitnessage-service/fitnessage/v2/{d}").ConfigureAwait(false);
            var scores = Field(ForDate(sleep, d), "sleepScores");
            var movement = Field(day, "movement");
            var recorded = ForDate(Field(weight, "dailyWeightSummaries"), d);
            double? grams = Number(Field(recorded, "summaryDTO"), "weight");
            if (Field(recorded, "allWeightMetrics") is { ValueKind: JsonValueKind.Array } measures)
                grams = measures.EnumerateArray().Where(x => Number(x, "weight") > 0)
                    .OrderByDescending(x => Number(x, "timestampGMT")).Select(x => Number(x, "weight")).FirstOrDefault() ?? grams;
            return new(Whole(movement, "steps") ?? Whole(Field(movement, "steps"), "value"),
                grams > 0 ? grams / 1000 : null, Whole(Field(day, "heartRate"), "restingValue"),
                Whole(Field(scores, "overall"), "value"), Whole(Field(day, "stress"), "avgLevel"),
                Number(age, "fitnessAge"), partial);
        }
        finally { _gate.Release(); }
    }

    public async Task<Pulse[]> ReadPulse(GarminActivity activity, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_clock.GetUtcNow() < _retryAt) throw new GarminThrottle(_retryAt);
            using var response = await Search(Root + "/download-service/files/activity/" +
                activity.Id.ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
            var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            return await Task.Run(() => FitPulse.Decode(bytes, activity.FitStart, ct), ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }
}
