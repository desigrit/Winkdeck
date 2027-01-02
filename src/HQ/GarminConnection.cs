using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace HQ;

internal sealed partial class MainWindow
{
    readonly GarminKeyStore _garminStore = new(Preferences.Folder);
    readonly SemaphoreSlim _garminSignal = new(0, 1);
    readonly Dictionary<DateOnly, (WorkoutMonth Month, DateTimeOffset Checked)> _calendars = [];
    Garmin? _garmin;
    DateOnly _garminToday = DateOnly.FromDateTime(DateTime.Today);
    bool _previousMonth, _replaceGarminKey;
    DateTimeOffset _garminRetry, _garminAutoRetry;
    string? _garminError;
    CancellationTokenSource? _monthRequest, _dayRequest;

    DateOnly DisplayMonth => new DateOnly(_garminToday.Year, _garminToday.Month, 1).AddMonths(_previousMonth ? -1 : 0);
    WorkoutMonth? Workouts => _calendars.GetValueOrDefault(DisplayMonth).Month;
    bool HasGarmin => App.Testing ? _calendars.Count != 0 : _garminStore.Exists;

    void ShowGarmin()
    {
        if (_closed) return;
        GarminTile();
        if (_settings != null && _page == GarminPage) Settings(GarminPage);
    }

    void GarminVisibility(bool enabled)
    {
        if (enabled) { Wake(_garminSignal); return; }
        CancelGarminReads();
        _calendars.Clear();
        _previousMonth = false;
        _garminError = null;
    }

    void CancelGarminReads()
    {
        _monthRequest?.Cancel();
        _monthRequest = null;
        ResetWorkout();
    }

    Task GarminRefresh()
    {
        if (!_prefs.Tiles[GarminPage].Enabled || !HasGarmin || _monthRequest != null ||
            (_settings != null && _page == GarminPage && _replaceGarminKey))
            return Task.CompletedTask;
        var today = DateOnly.FromDateTime(DateTime.Today);
        if (_garminToday != today)
        {
            _garminToday = today;
            _previousMonth = false;
            _calendars.Clear();
            CancelGarminReads();
            GarminTile();
        }
        if (_garminDate != null || _garminRetry > DateTimeOffset.Now || _garminAutoRetry > DateTimeOffset.Now ||
            DateTimeOffset.Now - _calendars.GetValueOrDefault(DisplayMonth).Checked < TimeSpan.FromMinutes(15))
            return Task.CompletedTask;
        return ReadGarmin();
    }

    string GarminProblem(Exception e)
    {
        if (e is GarminThrottle pause)
        {
            _garminRetry = pause.RetryAt.ToLocalTime();
            return $"Garmin is busy. Try again after {_garminRetry:t}.";
        }
        return e switch
        {
            HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden }
                or ArgumentException => "Check your Garmin key in Settings.",
            InvalidDataException or JsonException => "Garmin returned incomplete data.",
            IOException or CryptographicException or UnauthorizedAccessException => "Windows couldn’t access the saved key.",
            OperationCanceledException => "Garmin took too long to respond.",
            _ => "Couldn’t reach Garmin. Try again."
        };
    }

    async Task ReadGarmin(string? key = null)
    {
        if (_closed || App.Testing || _monthRequest != null) return;
        if (_garminRetry > DateTimeOffset.Now)
        {
            _garminError = $"Try again after {_garminRetry:t}.";
            ShowGarmin();
            return;
        }
        using var request = CancellationTokenSource.CreateLinkedTokenSource(Lifetime);
        request.CancelAfter(TimeSpan.FromSeconds(60));
        _monthRequest = request;
        _garminError = null;
        var date = key != null ? DateOnly.FromDateTime(DateTime.Today) : DisplayMonth;
        ShowGarmin();
        try
        {
            var api = key == null ? _garmin ??= new Garmin(_garminStore.Read()) : new Garmin(key);
            var month = await api.ReadMonth(date, request.Token);
            if (_closed || _monthRequest != request) return;
            if (key != null)
            {
                // Never replace a working credential before verifying the new one.
                _garminStore.Save(key);
                ResetWorkout();
                _calendars.Clear();
                _garminToday = date;
                _previousMonth = _replaceGarminKey = false;
                _garmin = api;
                if (!_prefs.Tiles[GarminPage].Enabled)
                {
                    _prefs.Tiles[GarminPage].Enabled = true;
                    Relayout(); Save();
                }
            }
            _calendars[month.Month] = (month, DateTimeOffset.Now);
            _garminAutoRetry = default;
        }
        catch (Exception e) when (!_closed && _monthRequest == request)
        {
            _garminError = GarminProblem(e);
            if (key == null && e is not GarminThrottle)
                _garminAutoRetry = DateTimeOffset.Now.AddMinutes(e is HttpRequestException
                    { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } ? 60 : 2);
        }
        catch (Exception) when (_closed || _monthRequest != request) { }
        finally
        {
            if (_monthRequest == request) { _monthRequest = null; ShowGarmin(); }
        }
    }

    void DisconnectGarmin()
    {
        if (App.Testing) return;
        try
        {
            _garminStore.Remove();
            GarminVisibility(false);
            _garmin = null;
            _garminRetry = default;
            _replaceGarminKey = false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { _garminError = "Windows couldn’t remove the key. Check file permissions and try again."; }
        ShowGarmin();
    }

    void GarminSettings()
    {
        bool saved = HasGarmin;
        if (_monthRequest != null) Hint("Checking workout dates…", true);
        else if (!saved || _replaceGarminKey)
        {
            Hint(_replaceGarminKey ? "Replace your key" : "Connect Garmin", true);
            Hint("Create a Personal API key in Garmin Connect on the web. Windows encrypts your key for this account.");
            var field = Row().At(Password("Personal API key", ""), 0, 0, 700, 58);
            field.PasswordRevealMode = PasswordRevealMode.Hidden;
            field.MaxLength = 4096;
            var row = Row();
            var button = row.At(Btn(_replaceGarminKey ? "Update key" : "Connect Garmin", () =>
            {
                string key = field.Password.Trim();
                field.Password = "";
                if (key.Length > 0) _ = ReadGarmin(key);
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
            bool visible = _prefs.Tiles[GarminPage].Enabled;
            Hint(!visible ? "Updates paused" : Workouts != null ? $"Updated {_calendars[DisplayMonth].Checked:t}" :
                "Personal API key saved", true);
            Hint("Tap the month to switch calendars. Pick a date to see its workouts or daily stats.");
            var row = Row();
            row.At(Btn("Refresh", () => { ResetWorkout(); _ = ReadGarmin(); }, "\uE72C", 21, Ink, Bg),
                0, 0, 190, 56).IsEnabled = visible;
            row.At(Btn("Replace key", () =>
            {
                _replaceGarminKey = true; _garminError = null; ShowGarmin();
            }, size: 21), 202, 0, 195, 56);
            row.At(Btn("Disconnect", DisconnectGarmin, size: 21, bg: Clear, color: Muted), 409, 0, 175, 56);
            var unit = Row();
            unit.Label("Weight unit", 3, 0, 260, 58, 22, Ink, true);
            foreach (bool pounds in new[] { false, true })
            {
                bool selected = _prefs.GarminPounds == pounds;
                unit.At(Btn(pounds ? "lb" : "kg", () =>
                {
                    _prefs.GarminPounds = pounds;
                    Save(); ShowGarmin();
                }, size: 21, bg: selected ? Ink : Pad, color: selected ? Bg : Ink), pounds ? 575 : 439, 0, 126, 54);
            }
        }
        if (_garminError != null) Hint(_garminError);
    }
}
