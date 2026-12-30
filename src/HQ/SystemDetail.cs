using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using System.Numerics;
using Windows.UI;
using static System.MathF;
using Align = Microsoft.Graphics.Canvas.Text.CanvasHorizontalAlignment;

namespace HQ;

internal sealed partial class SystemFace
{
    ResourceKind? _resource;
    Metrics _selected = Unavailable;
    bool _snapshot, _entering;
    Traffic? _total;
    double[] _from = [], _to = [];
    AppUsage[] _segments = [];
    readonly Color _track = ColorOf(Dark ? "393D43" : "E2E5E9");
    readonly Color _other = ColorOf(Dark ? "959DA9" : "727884");
    public static float DetailFooter(float height) => Math.Clamp(height * .235f, 61, 88);

    // Use a single native-resolution surface for the readout and chart. Only
    // the marks interpolate between live readings. Peak is one complete sample.
    public void UpdateDetail(ResourceKind kind, Metrics sample, Metrics[] history, int seconds,
        bool snapshot, bool change, Traffic? total)
    {
        bool first = _resource == null;
        if (!change && !first && snapshot && ReferenceEquals(_selected, sample) && kind != ResourceKind.Network) return;
        _resource = kind;
        _snapshot = snapshot;
        _selected = sample;
        _history = history.Length > 0 ? history : [Unavailable];
        _seconds = seconds;
        _total = total;
        var gpu = sample.Graphics;
        double[] next = [];
        string help;
        switch (kind)
        {
            case ResourceKind.Cpu:
                next = sample.Processor?.Cores ?? [];
                help = $"CPU {PercentText(sample.Cpu)}, {Format(sample.Processor?.Watts ?? double.NaN, 0)} watts";
                if (next.Length > 0) help += $", core {Array.IndexOf(next, next.Max()) + 1} at {PercentText(next.Max())}";
                break;
            case ResourceKind.Gpu:
                next = gpu == null ? [double.NaN, double.NaN, double.NaN, double.NaN] :
                    [gpu.ThreeD, gpu.Compute, gpu.Decode, gpu.Encode];
                help = $"GPU {PercentText(sample.Gpu)}, {Format(gpu?.Watts ?? double.NaN, 0)} watts, {Format(gpu?.Celsius ?? double.NaN, 0)} degrees Celsius";
                break;
            case ResourceKind.Vram:
                _segments = gpu?.Allocations ?? [];
                if (double.IsFinite(sample.Vram) && sample.Capacity > 0)
                {
                    var other = new AppUsage("Other", Math.Max(0, sample.Vram - _segments.Sum(a => a.Value)));
                    next = [_segments.Length > 0 ? _segments[0].Value : 0, _segments.Length > 1 ? _segments[1].Value : 0, other.Value];
                    _segments = [.._segments, other];
                }
                help = $"VRAM {sample.MemoryLabel} of {Format(sample.Capacity, 0)} G, " +
                    string.Join(", ", _segments.Select(a => a.Name + " " + Format(a.Value, 1) + " G"));
                break;
            default:
                bool gigabit = sample.Down >= 1000 || sample.Up >= 1000;
                string Speed(double value)
                {
                    if (gigabit) value /= 1000;
                    return Format(value, value >= 100 ? 0 : 1);
                }
                _values[3] = Speed(sample.Down);
                _values[4] = Speed(sample.Up);
                _rateUnit = gigabit ? "Gbps" : "Mbps";
                help = $"Download {Reading(3)}, Upload {Reading(4)}, {Volume(total?.Received)} received, {Volume(total?.Sent)} sent";
                // Reinsert the actual spike into an averaged hour/day trace.
                if (snapshot && sample != Unavailable && seconds > 300)
                    _history = _history.Where(p => p.At != sample.At).Append(sample).OrderBy(p => p.At).ToArray();
                _speed = (float)NetworkScale(_history);
                break;
        }
        _surface.Named((snapshot ? "Peak " : "Now ") + help);
        _entering = change || first || next.Length != _to.Length;
        _from = _entering ? new double[next.Length] : _to;
        bool changed = !_to.SequenceEqual(next);
        _to = next;
        bool animate = _motion && (_entering || changed);
        _progress = animate ? 0 : 1;
        _duration = _entering ? .303f : .32f;
        _lastPaint = 0;
        if (animate) _clock.Restart();
        Animate(animate);
        if (change && _motion && !first) Arrive(_surface, snapshot ? 12 : -12);
        _surface.Invalidate();
    }

    static string PercentText(double d) => double.IsFinite(d) ? Format(d, 0) + "%" : "N/A";
    static string Volume(double? bytes)
    {
        if (bytes == null) return "N/A";
        double n = bytes.Value;
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        int i = 0;
        while (n >= 1000 && i < units.Length - 1) { n /= 1000; i++; }
        return Format(n, n < 100 && i > 0 ? 1 : 0) + " " + units[i];
    }
    float MarkValue(int index)
    {
        double now = _to[index];
        if (!double.IsFinite(now)) return 0;
        float delay = _entering ? Min(.22f, index * .023f) : 0;
        float t = Math.Clamp((_progress - delay) / (1 - delay), 0, 1);
        double old = double.IsFinite(_from[index]) ? _from[index] : 0;
        return (float)(now + (old - now) * Pow(1 - t, 3));
    }

    void DrawDetail(CanvasDrawingSession ds)
    {
        float scale = Math.Clamp(Min(_w / 440, (_h + 58) / 294), .78f, 1.32f);
        float x = Margin, w = _w - 2 * x, body = _h - DetailFooter(_h + 58);
        float hero = Min(body * .36f, 66 * scale);
        float y = hero * .52f, top = hero + 1, height = body - top - 9 * scale;
        var sample = _selected;
        var gpu = sample.Graphics;
        switch (_resource)
        {
            case ResourceKind.Cpu:
                Text(ds, PercentText(sample.Cpu), x, y, w, 46 * scale, _ink);
                if (sample.Processor is { } cpu)
                {
                    float start = x + (sample.Cpu >= 99.5 ? 127 : sample.Cpu >= 9.5 ? 105 : 80) * scale;
                    if (double.IsFinite(cpu.GHz) && double.IsFinite(sample.Cpu))
                        Text(ds, FormattableString.Invariant($"{cpu.GHz:0.00} GHz"), start, y + 7 * scale,
                            110 * scale, 19 * scale, _muted, strong: false);
                    Sensors(ds, y, scale, cpu.Watts, double.NaN);
                }
                CoreBars(ds, x, top, w, height, scale);
                break;
            case ResourceKind.Gpu:
                Text(ds, PercentText(sample.Gpu), x, y, w, 46 * scale, _ink);
                Sensors(ds, y, scale, gpu?.Watts ?? double.NaN, gpu?.Celsius ?? double.NaN);
                EngineBars(ds, x, top, w, height, scale);
                break;
            case ResourceKind.Vram:
                MemoryBreakdown(ds, x, y, top, w, height, scale);
                break;
            case ResourceKind.Network:
                InlineRates(ds, new Rect(x, 0, w, hero), true);
                TrafficChart(ds, x, top, w, height, scale);
                break;
        }
    }

    void Sensors(CanvasDrawingSession ds, float y, float s, double watts, double temp)
    {
        float right = _w - Margin;
        if (double.IsFinite(temp))
        {
            float tx = right - 60 * s;
            ds.DrawCircle(tx, y + 5 * s, 3.8f * s, _muted, 1.6f * s);
            ds.DrawRoundedRectangle(tx - 2.5f * s, y - 9 * s, 5 * s, 12 * s, 2.5f * s, 2.5f * s, _muted, 1.55f * s);
            ds.DrawLine(tx, y - s, tx, y + 5 * s, _muted, 1.55f * s);
            ds.FillCircle(tx, y + 5 * s, 1.25f * s, _muted);
            Text(ds, Format(temp, 0) + "°C", right - 53 * s, y, 53 * s, 21 * s, _ink, Align.Right);
            right -= 86 * s;
        }
        if (!double.IsFinite(watts)) return;
        float tx2 = right - (watts >= 99.5 ? 73 : 62) * s;
        Vector2[] bolt = [new(2, -9), new(-6, 1.4f), new(-1, 1.4f), new(-2, 9), new(6, -1.4f), new(1, -1.4f)];
        for (int i = 0; i < bolt.Length; i++) bolt[i] = new Vector2(tx2, y) + bolt[i] * s;
        using var path = CanvasGeometry.CreatePolygon(ds, bolt);
        ds.DrawGeometry(path, _muted, 1.55f * s);
        Text(ds, Format(watts, 0) + " W", right - 64 * s, y, 64 * s, 21 * s, _ink, Align.Right);
    }

    void CoreBars(CanvasDrawingSession ds, float x, float top, float w, float height, float s)
    {
        int count = _to.Length;
        if (count == 0) { Text(ds, "N/A", x, top + height / 2, w, 18 * s, _muted, Align.Center); return; }
        float step = w / count, bar = Min(step * .63f, 17 * s);
        float h = height - 22 * s, radius = bar / 2;
        int hot = Array.IndexOf(_to, _to.Max());
        int skip = step >= 15 ? 1 : (int)Ceiling(29 / step);
        for (int i = 0; i < count; i++)
        {
            float cx = x + step * (i + .5f), mark = Math.Clamp(MarkValue(i) / 100, 0, 1) * h;
            bool highlight = i == hot && _to[i] > 0;
            var color = _colors[0];
            ds.FillRoundedRectangle(cx - radius, top, bar, h, radius, radius, _track);
            if (mark > 0)
            {
                float r = Min(radius, mark / 2);
                ds.FillRoundedRectangle(cx - radius, top + h - mark, bar, mark, r, r, Alpha(color, highlight ? 1 : .61f));
            }
            if (i % skip == 0 || skip > 1 && i == hot && i % skip * step >= 18 && (skip - i % skip) * step >= 18)
                Text(ds, (i + 1).ToString(), cx - 19, top + height - 7 * s, 38,
                    Min(14 * s, Max(11, step * .82f)), highlight ? color : _muted, Align.Center, highlight);
        }
    }

    void EngineBars(CanvasDrawingSession ds, float x, float top, float w, float height, float s)
    {
        string[] labels = ["3D", "Compute", "Decode", "Encode"];
        float left = x + 94 * s, width = w - 152 * s, r = 4.3f * s;
        for (int i = 0; i < 4; i++)
        {
            float cy = top + (i + .5f) * height / 4;
            Text(ds, labels[i], x, cy, 90 * s, 17 * s, _muted, strong: false);
            float mark = width * Math.Clamp(MarkValue(i) / 100, 0, 1);
            ds.FillRoundedRectangle(left, cy - r, width, 2 * r, r, r, _track);
            if (mark > 0) ds.FillRoundedRectangle(left, cy - r, mark, 2 * r, Min(r, mark / 2), r, _colors[1]);
            Text(ds, PercentText(_to[i]), x + w - 54 * s, cy, 54 * s, 17 * s, _ink, Align.Right);
        }
    }

    void MemoryBreakdown(CanvasDrawingSession ds, float x, float y, float top, float w, float h, float s)
    {
        var sample = _selected;
        bool valid = double.IsFinite(sample.Vram) && sample.Capacity > 0;
        Text(ds, sample.MemoryLabel, x, y, w, 44 * s, _ink);
        if (!valid) return;
        float start = x + (sample.Vram >= 9.95 ? 134 : 109) * s;
        Text(ds, "/ " + Format(sample.Capacity, 0) + " G", start, y + 7 * s, 86 * s, 19 * s, _muted, strong: false);
        float right = x + w;
        Text(ds, Format(Math.Max(0, sample.Capacity - sample.Vram), 1) + " G", right - 143 * s, y, 106 * s, 21 * s, _ink, Align.Right);
        Text(ds, "free", right - 33 * s, y + s, 33 * s, 17 * s, _muted, Align.Right, false);

        float by = top + .12f * h, r = 7.5f * s;
        Color[] colors = [_colors[2], _colors[1], _other];
        using (var mask = CanvasGeometry.CreateRoundedRectangle(ds, x, by, w, r * 2, r, r))
        using (ds.CreateLayer(1, mask))
        {
            ds.FillRectangle(x, by, w, 2 * r, _track);
            float at = x;
            for (int i = 0; i < 3; i++)
            {
                float size = (float)(w * MarkValue(i) / sample.Capacity);
                if (size <= 0) continue;
                float gap = at > x ? Min(2 * s, size * .18f) : 0;
                ds.FillRectangle(at + gap, by, size - gap, 2 * r, colors[i]);
                at += size;
            }
        }
        float step = w / _segments.Length;
        for (int i = 0; i < _segments.Length; i++)
        {
            float left = x + step * i, center = top + .54f * h;
            var segment = _segments[i];
            ds.FillCircle(left + 4.3f * s, center, 4.3f * s, i == _segments.Length - 1 ? _other : colors[i]);
            using var format = new CanvasTextFormat
            {
                FontFamily = "Segoe UI", FontSize = 17 * s, VerticalAlignment = CanvasVerticalAlignment.Center,
                WordWrapping = CanvasWordWrapping.NoWrap, TrimmingGranularity = CanvasTextTrimmingGranularity.Character,
                TrimmingSign = CanvasTrimmingSign.Ellipsis
            };
            ds.DrawText(segment.Name, new Rect(left + 14 * s, center - 13 * s, step - 21 * s, 26 * s), _muted, format);
            Text(ds, Format(segment.Value, 1) + " G", left, top + .84f * h, step, 23 * s, _ink);
        }
    }

    void TrafficChart(CanvasDrawingSession ds, float x, float top, float w, float height, float s)
    {
        float span = w - 8, left = x + 4;
        float chart = height - 25 * s;
        double down = 0, up = 0;
        foreach (var item in _history)
        {
            if (double.IsFinite(item.Down)) down = Math.Max(down, item.Down);
            if (double.IsFinite(item.Up)) up = Math.Max(up, item.Up);
        }
        float ratio = (float)Math.Clamp(down / Math.Max(.001, down + up), .32, .68);
        float zero = top + ratio * chart;
        float amplitude = (float)(chart * Math.Min(ratio * _speed / Math.Max(.001, down), (1 - ratio) * _speed / Math.Max(.001, up)) * .88);
        if (down + up == 0) amplitude = chart / 2;
        ds.DrawLine(left, zero, left + span, zero, _line);
        Trace(ds, 3, left, zero - amplitude, span, amplitude, _colors[3], 1);
        Trace(ds, 4, left, zero + amplitude, span, -amplitude, _colors[4], 1);
        float pos = left + span * (1 - (float)Math.Clamp((_history[^1].At - _selected.At).TotalSeconds / _seconds, 0, 1));
        if (_snapshot && _selected != Unavailable)
            for (float v = top; v < top + chart; v += 5) ds.DrawLine(pos, v, pos, v + 2, _muted, 1);
        for (int j = 0; j < 2; j++)
        {
            double value = j == 0 ? _selected.Down : _selected.Up;
            if (double.IsFinite(value))
                ds.FillCircle(pos, zero + (j == 0 ? -1 : 1) * amplitude * (float)(value / _speed), 3.7f * s, _colors[3 + j]);
            var v = j == 0 ? Volume(_total?.Received) + " received" : Volume(_total?.Sent) + " sent";
            float tx = j == 0 ? x : x + w;
            float size = Min(16 * s, w / 20);
            float cy = top + height - 9 * s;
            using var format = new CanvasTextFormat { FontFamily = "Segoe UI", FontSize = size, WordWrapping = CanvasWordWrapping.NoWrap };
            using var layout = new CanvasTextLayout(ds, v, format, w / 2 - 15, 30);
            if (j == 1) tx -= (float)layout.LayoutBounds.Width + size;
            Arrow(ds, 3 + j, tx + .34f * size, cy, .78f * size);
            Text(ds, v, tx + size, cy, w / 2, size, _muted, strong: false);
        }
    }
}
