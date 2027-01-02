using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace HQ;

internal sealed partial class MainWindow
{
    readonly GarminKeyStore _garminStore = new(Preferences.Folder);
    Garmin? _garmin;
    WorkoutMonth? _workouts;
    DateTimeOffset _garminUpdated, _garminRetry;
    string? _garminError;
    bool _garminBusy, _replaceGarminKey;

    void ShowGarmin()
    {
        if (!_closed && _settings != null && _page == GarminPage) Settings(GarminPage);
    }

    async Task ReadGarmin(DateOnly date, string? key = null)
    {
        if (_closed || App.Testing || _garminBusy) return;
        if (_garminRetry > DateTimeOffset.Now)
        {
            _garminError = $"Garmin is limiting requests. Try again after {_garminRetry:t}.";
            ShowGarmin();
            return;
        }
        _garminBusy = true;
        _garminError = null;
        ShowGarmin();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Lifetime);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            var api = key == null ? _garmin ??= new Garmin(_garminStore.Read()) : new Garmin(key);
            var month = await api.ReadMonth(date, timeout.Token);
            if (_closed) return;
            // A failed replacement must leave both the previous connection and its data intact.
            if (key != null) _garminStore.Save(key);
            _garmin = api;
            _workouts = month;
            _garminUpdated = DateTimeOffset.Now;
            _replaceGarminKey = false;
        }
        catch (GarminThrottle e)
        {
            _garminRetry = e.RetryAt.ToLocalTime();
            _garminError = $"Garmin is limiting requests. Try again after {_garminRetry:t}.";
        }
        catch (Exception e)
        {
            _garminError = e switch
            {
                HttpRequestException { StatusCode: HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden }
                    or ArgumentException => "Check your Garmin Personal API key and its expiration date.",
                InvalidDataException or JsonException => "Garmin returned an incomplete activity list. Try again later.",
                IOException or CryptographicException or UnauthorizedAccessException => "Windows couldn’t access the saved key. Try connecting again.",
                OperationCanceledException => "Garmin took too long to respond. Try again.",
                _ => "Couldn’t reach Garmin. Check your connection and try again."
            };
        }
        finally { _garminBusy = false; ShowGarmin(); }
    }

    void DisconnectGarmin()
    {
        if (_garminBusy || App.Testing) return;
        try
        {
            _garminStore.Remove();
            _garmin = null;
            _workouts = null;
            _garminError = null;
            _replaceGarminKey = false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { _garminError = "Windows couldn’t remove the key. Check file permissions and try again."; }
        ShowGarmin();
    }

    void GarminSettings(Canvas panel)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        bool saved = App.Testing ? _workouts != null : _garminStore.Exists;
        panel.At(Round(Card, 30), 402, 108, 778, 582);
        panel.At(TileIcon(GarminPage, Muted), 438, 143, 32, 32);
        panel.Label("Garmin Connect", 486, 129, 570, 58, 32, Ink, true);
        panel.At(Scroll(_options!), 436, 213, 733, 457);
        if (_garminBusy)
        {
            Hint("Checking workout dates…", true);
        }
        else if (!saved || _replaceGarminKey)
        {
            Hint(_replaceGarminKey ? "Replace your key" : "Connect your account", true);
            Hint("Create a Personal API key in Garmin Connect on the web. Winkdeck reads your activity dates and saves the key encrypted for this Windows account.");
            var field = Row().At(Password("Personal API key", ""), 0, 0, 700, 58);
            field.PasswordRevealMode = PasswordRevealMode.Hidden;
            field.MaxLength = 4096;
            var row = Row();
            var button = row.At(Btn(_replaceGarminKey ? "Update key" : "Connect Garmin", () =>
            {
                string key = field.Password.Trim();
                field.Password = "";
                if (key.Length > 0) _ = ReadGarmin(today, key);
            }, size: 21, bg: Ink, color: Bg), 0, 0, 222, 56);
            button.IsEnabled = false;
            field.PasswordChanged += (_, _) => button.IsEnabled = !string.IsNullOrWhiteSpace(field.Password);
            if (saved) row.At(Btn("Cancel", () =>
            {
                _replaceGarminKey = false; _garminError = null; ShowGarmin();
            }, size: 21), 235, 0, 150, 56);
        }
        else
        {
            Hint(_workouts == null ? "Personal API key saved" : "Connected", true);
            Hint(_workouts == null ? "Read this month’s recorded activities." :
                $"Last checked {_garminUpdated:g}. Multiple activities on one day count as one workout day.");
            var row = Row();
            row.At(Btn("Refresh", () => _ = ReadGarmin(_workouts?.Month ?? today), "\uE72C", 21, Ink, Bg), 0, 0, 190, 56);
            row.At(Btn("Replace key", () =>
            {
                _replaceGarminKey = true; _garminError = null; ShowGarmin();
            }, size: 21), 202, 0, 195, 56);
            row.At(Btn("Disconnect", DisconnectGarmin, size: 21, bg: Clear, color: Muted), 409, 0, 175, 56);
            if (_garminError == null && (_workouts == null || DateTimeOffset.Now - _garminUpdated >= TimeSpan.FromMinutes(15)))
                panel.Loaded += (_, _) =>
                {
                    if (_settings == panel && !_garminBusy) _ = ReadGarmin(today);
                };
        }
        if (_garminError != null) Hint(_garminError);
        if (_workouts is { } month) WorkoutDates(panel, month, today);
        else
        {
            panel.At(TileIcon(GarminPage, Muted), 1523, 304, 56, 56);
            panel.Label("Workout dates", 1214, 374, 674, 54, 28, Ink, true, TextAlignment.Center);
            panel.Label(_garminBusy ? "Reading activities…" : "Your month will appear here.", 1214, 433, 674, 43, 21, Muted, align: TextAlignment.Center);
        }
    }

    void WorkoutDates(Canvas panel, WorkoutMonth data, DateOnly today)
    {
        var month = data.Month;
        var current = new DateOnly(today.Year, today.Month, 1);
        var calendar = panel.At(new Canvas(), 1214, 108, 674, 582);
        calendar.Label(month.ToString("MMMM yyyy", CultureInfo.InvariantCulture), 31, 16, 430, 62, 31, Ink, true);
        bool latest = month == current;
        if (!_garminBusy && !_replaceGarminKey)
            calendar.At(Btn(latest ? "Previous month" : "This month",
                () => _ = ReadGarmin(latest ? current.AddMonths(-1) : today),
                latest ? "\uE76B" : "\uE76C", 21, Card), 421, 18, 219, 58);
        calendar.Label($"{data.Days.Length} workout {(data.Days.Length == 1 ? "day" : "days")}   ·   " +
            $"{data.Activities} {(data.Activities == 1 ? "activity" : "activities")}", 33, 81, 608, 47, 22, Muted);
        int first = ((int)month.DayOfWeek + 6) % 7;
        for (int i = 0; i < 7; i++)
            calendar.Label(CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedDayNames[(i + 1) % 7],
                36 + i * 86, 152, 86, 43, 20, Muted, align: TextAlignment.Center);
        for (int day = 1; day <= DateTime.DaysInMonth(month.Year, month.Month); day++)
        {
            var date = month.AddDays(day - 1);
            int slot = first + day - 1, x = 36 + slot % 7 * 86, y = 204 + slot / 7 * 60;
            bool trained = data.Days.Any(d => d.Date == date);
            if (trained) calendar.At(Round(Teal, 26), x + 17, y, 52, 52);
            var label = calendar.Label(day.ToString(), x, y, 86, 52, 23, trained ? Bg : Ink, trained, TextAlignment.Center);
            label.Named(date.ToLongDateString() + (trained ? ", workout" : ""));
            if (date > today) label.Opacity = .48;
            if (date == today) calendar.At(Round(Dark ? Accent : "865C00", 2), x + 36, y + 54, 14, 4);
        }
        Arrive(calendar);
    }
}
