using System.Globalization;

namespace HQ;

internal sealed partial class MainWindow
{
    DateOnly? _garminDate;
    GarminActivity[] _sessions = [];
    int _sessionIndex;
    bool _showDay;
    DayStats? _dayStats;
    Pulse[]? _heart;
    string? _dayError;
    static readonly CultureInfo CalendarCulture = CultureInfo.InvariantCulture;

    void ResetWorkout()
    {
        _dayRequest?.Cancel();
        _dayRequest = null;
        _garminDate = null;
        _sessions = [];
        _sessionIndex = 0;
        _dayStats = null;
        _heart = null;
        _dayError = null;
    }

    void GarminBack()
    {
        var selected = _garminDate;
        ResetWorkout();
        GarminTile(-12);
        if (selected is DateOnly date)
            _panels[GarminPage].Children.OfType<Button>().FirstOrDefault(b => b.Tag is DateOnly d && d == date)
                ?.Focus(FocusState.Programmatic);
    }

    void ChangeMonth()
    {
        CancelGarminReads();
        _previousMonth = !_previousMonth;
        _garminError = null;
        if (Workouts == null || DateTimeOffset.Now - _calendars[DisplayMonth].Checked >= TimeSpan.FromMinutes(15))
            _ = ReadGarmin();
        GarminTile(_previousMonth ? -12 : 12);
    }

    void SelectDate(DateOnly date, WorkoutDay? day)
    {
        ResetWorkout();
        _garminDate = date;
        _sessions = day?.Sessions ?? [];
        _showDay = _sessions.Length == 0;
        _ = ReadGarminDetail();
    }

    async Task ReadGarminDetail()
    {
        if (_garminDate is not DateOnly date) return;
        _dayRequest?.Cancel();
        _dayRequest = null;
        _dayError = null;
        bool day = _showDay;
        if (App.Testing || _garmin == null || (day ? _dayStats != null : _heart != null))
        {
            GarminTile(12);
            return;
        }
        using var request = CancellationTokenSource.CreateLinkedTokenSource(Lifetime);
        request.CancelAfter(TimeSpan.FromSeconds(50));
        _dayRequest = request;
        GarminTile(12);
        try
        {
            if (day)
            {
                var stats = await _garmin.ReadDay(date, request.Token);
                if (_dayRequest == request) _dayStats = stats;
            }
            else
            {
                var values = await _garmin.ReadPulse(_sessions[_sessionIndex], request.Token);
                if (_dayRequest == request) _heart = values;
            }
        }
        catch (Exception e)
        {
            if (_dayRequest == request && !_closed) _dayError = GarminProblem(e);
        }
        finally
        {
            if (_dayRequest == request && !_closed)
            {
                _dayRequest = null;
                GarminTile();
            }
        }
    }

    void GarminTile(double motion = 0)
    {
        var c = _panels[GarminPage];
        c.Children.Clear();
        if (!_boxes.TryGetValue(GarminPage, out var box)) return;
        double w = box.Width, h = box.Height;
        if (_garminDate is DateOnly date) GarminDetail(c, date, w, h);
        else
        {
            c.Heading(Mark.Pulse, "Garmin", w, 174);
            if (!HasGarmin)
            {
                c.Label("See your workout dates", 12, h / 2 - 41, w - 24, 54, 22, Muted, true, TextAlignment.Center);
                c.At(Btn("Connect Garmin", () => Settings(GarminPage), size: 21, bg: Ink, color: Bg),
                    (w - 218) / 2, h / 2 + 24, 218, 58);
            }
            else GarminCalendar(c, w, h);
        }
        if (motion != 0 && Motion) Arrive(c, motion);
    }

    void GarminCalendar(Canvas c, double w, double h)
    {
        var month = DisplayMonth;
        string name = month.ToString("MMMM yyyy", CalendarCulture);
        var button = c.At(HitArea(_previousMonth ? "This month" : "Previous month", ChangeMonth, false),
            w - 184, 7, 170, 52);
        var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, IsHitTestVisible = false };
        heading.Children.Add(Text(name, 18, Muted, true));
        heading.Children.Insert(_previousMonth ? 1 : 0, Icon(_previousMonth ? "\uE76C" : "\uE76B", 15, Muted));
        button.Content = heading;
        button.Padding = new(0, 0, 9, 0);
        button.HorizontalContentAlignment = HorizontalAlignment.Right;
        AutomationProperties.SetItemStatus(button, name);
        if (Workouts is not { } data)
        {
            c.Label(_garminError ?? "Checking workout dates…", 12, h / 2 - 38, w - 24, 56,
                18, Muted, align: TextAlignment.Center).TextWrapping = TextWrapping.Wrap;
            if (_garminError != null)
                c.At(Btn("Garmin settings", () => Settings(GarminPage), size: 20), (w-200)/2, h/2+30, 200, 52);
            return;
        }
        int count = data.Days.Length;
        if (_garminError != null)
            c.At(Btn("Saved", () => Settings(GarminPage), size: 15, bg: Clear, color: Orange), 136, 11, 62, 44);
        else if (w >= 393)
            c.Label("·   " + count + (count == 1 ? " day" : " days"), 139, 13, 82, 40, 16, Teal, true);
        int first = ((int)month.DayOfWeek + 6) % 7, length = DateTime.DaysInMonth(month.Year, month.Month);
        int weeks = (first + length + 6) / 7;
        double width = Math.Min(w - (w < 400 ? 32 : 48), 580), left = (w - width) / 2;
        double step = width / 7, high = Math.Min(62, (h - 91) / weeks);
        double y = 78 + (h - 91 - weeks * high) / 2;
        for (int i = 0; i < 7; i++)
            c.Label(CalendarCulture.DateTimeFormat.AbbreviatedDayNames[(i + 1) % 7], left + i * step, y - 24,
                step, 22, 14, Muted, align: TextAlignment.Center);
        var active = data.Days.ToDictionary(d => d.Date);
        for (int i = 0; i < length; i++)
        {
            var date = month.AddDays(i);
            int slot = first+i, col = slot%7;
            double x = left + col * step, top = y + slot/7 * high;
            double size = Math.Min(Math.Min(42, step - 5), Math.Min(high - 3, h > 345 ? 42 : 34));
            var workout = active.GetValueOrDefault(date);
            bool today = date == _garminToday, future = date > _garminToday;
            bool trained = workout != null;
            if (trained)
            {
                bool prev = col > 0 && active.ContainsKey(date.AddDays(-1));
                bool next = col < 6 && active.ContainsKey(date.AddDays(1));
                double l = prev ? -0.6 : (step-size)/2, r = next ? -0.6 : (step-size)/2;
                double radius = size/2;
                c.At(Round(Teal, 0), x+l, top+(high-size)/2, step-l-r, size).CornerRadius =
                    new(prev ? 0 : radius, next ? 0 : radius, next ? 0 : radius, prev ? 0 : radius);
            }
            string label = date.ToString("dddd, MMMM d", CalendarCulture);
            if (trained) label += $", {workout!.Activities} " + (workout.Activities == 1 ? "activity" : "activities");
            double font = Math.Clamp(high * .52, 15, h > 345 ? 21 : 18);
            var number = c.Label(date.Day.ToString(), x, top, step, high, font,
                trained ? Bg : future ? Muted : Ink, trained || today, TextAlignment.Center).Tabular();
            if (future) number.Opacity = .77;
            if (today)
                c.At(Round(trained ? Bg : Ink, 1.5), x+(step-12)/2, top+(high+size)/2-4, 12, 2);
            if (!future)
                c.At(HitArea(label, () => SelectDate(date, workout)), x, top, step, high).Tag = date;
        }
    }

    void GarminDetail(Canvas c, DateOnly date, double w, double h)
    {
        string dateTitle = date.ToString(w < 390 ? "MMM d" : "ddd, MMM d", CalendarCulture);
        var back = c.At(Btn(dateTitle, GarminBack, "\uE72B", 19, Clear, Muted), 12, 9, Math.Min(166, w-218), 49);
        back.Named("Back to calendar");
        back.HorizontalContentAlignment = HorizontalAlignment.Left; back.Padding = new(10,0,0,0);
        if (_sessions.Length > 0)
        {
            c.At(Round(Pad, 23), w - 208, 11, 188, 46);
            foreach (bool day in new[] { false, true })
            {
                bool chosen = _showDay == day;
                var tab = c.At(Btn(day ? "Day" : "Workout", () =>
                {
                    if (day == _showDay) return;
                    _showDay = day; _ = ReadGarminDetail();
                }, size: 17, bg: chosen ? Ink : Clear, color: chosen ? Bg : Ink), w-(day?97:205), 14, day?74:108, 40);
                AutomationProperties.SetItemStatus(tab, chosen ? "Selected" : "");
            }
        }
        else c.Label("No workout", w-177, 12, 153, 43, 17, Muted, align: TextAlignment.Right);
        if (!_showDay) GarminWorkout(c, _sessions[_sessionIndex], w, h);
        else if (_dayStats is { } daily) DailyReadings(c, daily, w, h);
        else DetailStatus(c, w, 65, h-75, "Reading daily stats…");
    }

    void DetailStatus(Canvas c, double w, double top, double height, string message)
    {
        if (_dayError == null)
            c.Label(message, 14, top, w-28, height, 17, Muted, align: TextAlignment.Center);
        else
        {
            var retry = c.At(Btn("Retry", () => _ = ReadGarminDetail(), "\uE72C", 17), (w-130)/2,
                top + height/2, 130, 44);
            c.Label(_dayError, 12, top + height/2 - 49, w-24, 46, 16, Muted, align: TextAlignment.Center)
                .TextWrapping = TextWrapping.Wrap;
            AutomationProperties.SetHelpText(retry, _dayError);
        }
    }

    void DailyReadings(Canvas c, DayStats stats, double w, double h)
    {
        double gap = 18, col = Math.Min(212,(w-2*gap)/3), x = (w-col*3)/2;
        double height = Math.Min(155,(h-75)/2), y = 64 + (h-75-height*2)/2;
        c.At(Round(EdgeColor, 0), x+6, y+height, 3*col-12, 1);
        void Cell(int n, string label, string? value, string tint, string? fallback = null)
        {
            double left = x+(n%3)*col, mid = y+(n/3+.5)*height;
            double size = value == null ? 15 : Math.Min(Math.Min(36, height*.37), col*.29);
            c.Label(label, left, mid-34, col, 26, col < 112 ? 15 : 17, Muted, align: TextAlignment.Center);
            c.Label(value ?? fallback ?? "No data", left, mid-9, col, 45, size, value != null ? tint : Muted,
                value != null, TextAlignment.Center).Tabular();
        }
        var weight = stats.Kilograms * (_prefs.GarminPounds ? 2.20462262 : 1);
        Cell(0, "Steps", stats.Steps?.ToString("N0"), Teal);
        Cell(1, "Sleep score", stats.Sleep?.ToString(), Purple);
        Cell(2, "Stress", stats.Stress?.ToString(), Orange);
        Cell(3, "RHR · bpm", stats.Resting?.ToString(), Dark ? "FF9DAD" : "AE3150");
        Cell(4, _prefs.GarminPounds ? "Weight · lb" : "Weight · kg", weight?.ToString("0.#"), Blue,
            stats.Partial ? null : "No weigh-in");
        Cell(5, "Fitness age", stats.FitnessAge?.ToString("0.#"), Ink);
        if (stats.Partial)
            c.At(Btn("Retry", () => { _dayStats = null; _ = ReadGarminDetail(); }, size: 14, bg: Card, color: Blue),
                (w-70)/2, y+height-17, 70, 34);
    }
}
