namespace HQ;

internal sealed partial class MainWindow
{
    static string GarminDuration(double seconds)
    {
        var value = TimeSpan.FromSeconds(Math.Round(Math.Clamp(seconds, 0, 31536000)));
        return value.TotalHours >= 1 ? $"{(int)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}" :
            $"{value.Minutes}:{value.Seconds:00}";
    }

    void GarminWorkout(Canvas c, GarminActivity activity, double w, double h)
    {
        bool multiple = _sessions.Length > 1, compact = h < 274;
        double inset = w < 390 ? 18 : 24;
        double titleWidth = w-2*inset-(multiple ? 85 : 0);
        c.Label(activity.Name, inset, 59, titleWidth, 36, compact ? 21 : 24, Ink, true);
        if (multiple)
        {
            var next = c.At(Btn($"{_sessionIndex+1}/{_sessions.Length}", () =>
            {
                _sessionIndex = (_sessionIndex+1)%_sessions.Length;
                _heart = null; _ = ReadGarminDetail();
            }, size: 17, bg: Clear, color: Teal), w-inset-77, 57, 84, 44);
            next.Named("Next workout");
            ((StackPanel)next.Content).Children.Add(Icon("\uE76C", 14, Teal));
        }
        var facts = new List<string>();
        if (activity.Start is DateTime start) facts.Add(Layout.Time(start));
        if (activity.Duration is double length) facts.Add(GarminDuration(length));
        if (activity.Calories is int kcal) facts.Add($"{kcal} kcal");
        string info = string.Join("   ·   ", facts);
        c.Label(info, inset, compact ? 89 : 94, w-2*inset, 27, w < 390 ? 16 : 18, Muted).Tabular();
        var read = c.At(HitArea(activity.Name + ", " + info, () => CardNotice(GarminPage, activity.Name), false),
            inset, 61, titleWidth, compact ? 52 : 60);
        ToolTipService.SetToolTip(read, activity.Name);
        double top = compact ? 116 : 128;
        if (_heart is not { Length: >= 2 } samples)
        {
            var summary = new List<string>();
            if (activity.Average > 0) summary.Add($"Avg {activity.Average}");
            if (activity.Peak > 0) summary.Add($"Peak {activity.Peak}");
            if (summary.Count > 0)
            {
                c.Label(string.Join("    ·    ", summary)+" bpm", inset, top, w-2*inset, 27, 17, Ink, true);
                top += 27;
            }
            DetailStatus(c, w, top, h-top-10, _heart == null ? "Reading heart rate…" : "No heart-rate trace recorded");
            return;
        }
        var plot = c.At(new Canvas { IsHitTestVisible = false }, inset, top, w-2*inset, h-top-10);
        HeartChart(plot, samples, activity);
    }

    static void HeartChart(Canvas plot, Pulse[] points, GarminActivity activity)
    {
        string color = Dark ? "FF8999" : "BD3053";
        double width = plot.Width, height = plot.Height, bottom = height-25;
        int seconds = Math.Max(points[^1].Second, (int)Math.Min(31536000, activity.Elapsed ?? 0));
        int average = activity.Average is > 0 ? activity.Average.Value : (int)Math.Round(points.Average(p => p.Bpm));
        var high = points.MaxBy(p => p.Bpm);
        int peak = activity.Peak is > 0 ? activity.Peak.Value : high.Bpm;
        int max = Math.Max(peak, high.Bpm), min = Math.Min(average, points.Min(p => p.Bpm));
        double span = Math.Max(10, max-min);
        double X(int t) => 3 + (width-6)*t/Math.Max(1,seconds);
        double Y(int bpm) => 30 + (bottom-33)*(max-bpm)/span;
        double avgY = Y(average);
        plot.At(new Line { X1 = 0, X2 = width, Y1 = 0, Y2 = 0, Stroke = Brush(Muted),
            StrokeDashArray = new DoubleCollection { 4, 4 }, StrokeThickness = 1.1, Opacity = .65 },
            0, avgY, width, 2);

        // Preserve both extremes per horizontal bucket. Break the stroke wherever
        // the watch stopped reporting rather than inventing readings through a gap.
        var path = new PathGeometry();
        PathFigure? curve = null;
        int previous = -1;
        void Add(Pulse p)
        {
            var point = new Point(X(p.Second), Y(p.Bpm));
            if (curve == null || p.Second - previous > 25)
            {
                curve = new PathFigure { StartPoint = point, IsFilled = false };
                path.Figures.Add(curve);
            }
            else curve.Segments.Add(new LineSegment { Point = point });
            previous = p.Second;
        }
        for (int i = 0; i < points.Length;)
        {
            int j = i+1;
            Pulse low = points[i], top = low;
            while (j < points.Length && (int)(X(points[j].Second)/2) == (int)(X(points[i].Second)/2)
                && points[j].Second - points[j-1].Second <= 25)
            {
                if (points[j].Bpm < low.Bpm) low = points[j];
                if (points[j].Bpm > top.Bpm) top = points[j];
                j++;
            }
            Add(low.Second <= top.Second ? low : top);
            if (low.Second != top.Second) Add(low.Second <= top.Second ? top : low);
            i = j;
        }
        plot.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = path, Stroke = Brush(color), StrokeThickness = 1.8,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        double px = X(high.Second);
        if (peak == high.Bpm)
            plot.At(new Ellipse { Fill = Brush(color), Stroke = Brush(Card), StrokeThickness = 2 }, px-5, Y(peak)-5, 10, 10);
        // Keep the entire trace readable. Put its dashed key across from the peak.
        double ax = px < width/2 ? width-124 : 0;
        plot.At(new Line { X2 = 19, Stroke = Brush(Muted), StrokeDashArray = new DoubleCollection { 3, 2 },
            StrokeThickness = 1.6 }, ax, 12, 20, 3);
        plot.Label($"Avg {average} bpm", ax+24, 0, 100, 23, 15, Muted, true).Tabular();
        plot.Label($"Peak {peak}", Math.Clamp(px-46, 0, width-92), 0, 92, 23, 16,
            color, true, TextAlignment.Center).Tabular();
        plot.Label("0:00", 0, height-23, 95, 23, 14, Muted);
        plot.Label(GarminDuration(seconds), width-115, height-23, 115, 23, 14, Muted, align: TextAlignment.Right);
        plot.Named($"Heart rate, average {average} bpm, peak {peak} bpm");
    }
}
