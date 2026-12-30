using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI.Text;
using System.Numerics;
using Windows.UI;
using static System.MathF;

namespace HQ;

internal sealed partial class SystemFace
{
    const float InlineNumberWidth = 61, InlineUnitWidth = 44;
    InlineReadout? _inline;

    void InlineRates(CanvasDrawingSession ds, Rect area, bool expanded = false)
    {
        var row = _inline ??= new();
        row.Down.Set(ds.Device, _values[3]);
        row.Up.Set(ds.Device, _values[4]);
        bool hasUnit = _values[3] != "N/A" || _values[4] != "N/A";
        if (hasUnit) row.Unit.Set(ds.Device, _rateUnit);

        // Center the fixed columns, including the unit slot even when offline.
        // Only a resize can move the arrows, slash or unit.
        const float number = 29;
        const float slash = number + InlineNumberWidth + 24.5f;
        const float up = slash + 24.5f;
        const float unit = up + number + InlineNumberWidth + 5;
        const float width = unit + InlineUnitWidth;
        float scale = expanded ? Min(1.28f, Min((float)area.Width / 320, (float)area.Height / 41))
            : Min(1, Min((float)area.Width / 392, (float)area.Height / 78));
        float x = (float)(area.X + (area.Width - width * scale) / 2);
        float y = (float)(area.Y + area.Height / 2);
        var before = ds.Transform;
        ds.Transform = Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(x, y) * before;
        try
        {
            void Direction(float center, int sign, Color color)
            {
                float tip = sign * 11.5f;
                ds.DrawLine(center, -tip, center, tip, color, 2.8f, row.Stroke);
                ds.DrawLine(center - 7.36f, sign * 4.14f, center, tip, color, 2.8f, row.Stroke);
                ds.DrawLine(center + 7.36f, sign * 4.14f, center, tip, color, 2.8f, row.Stroke);
            }
            Direction(9, 1, _colors[3]);
            row.Down.Draw(ds, number, 11, _ink);
            ds.DrawLine(slash + 5, -13, slash - 5, 13, Alpha(_muted, .54f), 1.65f, row.Stroke);
            Direction(up + 9, -1, _colors[4]);
            row.Up.Draw(ds, up + number, 11, _ink);
            if (hasUnit) row.Unit.Draw(ds, unit, 10, HoverInk(_muted, (int)ResourceKind.Network, .7f));
        }
        finally { ds.Transform = before; }
    }

    // Tide redraws at 30 fps. Only reshape text when its displayed value changes.
    sealed class InlineReadout : IDisposable
    {
        readonly CanvasTypography _digits = new();
        public readonly InlineLabel Down, Up, Unit = new();
        public readonly CanvasStrokeStyle Stroke = new() { StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round };

        public InlineReadout()
        {
            _digits.AddFeature(CanvasTypographyFeatureName.TabularFigures, 1);
            Down = new(_digits);
            Up = new(_digits);
        }

        public void Dispose()
        {
            Down.Dispose(); Up.Dispose(); Unit.Dispose(); _digits.Dispose(); Stroke.Dispose();
        }
    }

    sealed class InlineLabel(CanvasTypography? digits = null) : IDisposable
    {
        CanvasTextLayout? _layout;
        string? _value;
        float _baseline;

        public void Set(CanvasDevice device, string value)
        {
            if (_value == value && _layout?.Device == device) return;
            bool unit = digits == null;
            float width = unit ? InlineUnitWidth : InlineNumberWidth;
            using var font = new CanvasTextFormat
            {
                FontFamily = "Segoe UI",
                FontSize = unit ? 17 : 32,
                FontWeight = unit ? FontWeights.Normal : FontWeights.SemiBold,
                HorizontalAlignment = unit ? CanvasHorizontalAlignment.Left : CanvasHorizontalAlignment.Right,
                WordWrapping = CanvasWordWrapping.NoWrap
            };
            _layout?.Dispose();
            _layout = new CanvasTextLayout(device, value, font, width, 64);
            if (digits != null) _layout.SetTypography(0, value.Length, digits);
            _layout.SetCharacterSpacing(0, value.Length, 0, unit ? -.2f : -.8f, 0);
            // Rounding just below 100 or 1000 can produce "100.0" or "1000".
            // Fit only that reading, leaving its neighbors at their usual size.
            float measured = (float)_layout.LayoutBounds.Width;
            if (measured > width) _layout.SetFontSize(0, value.Length, font.FontSize * width / measured);
            _baseline = _layout.LineMetrics[0].Baseline;
            _value = value;
        }

        public void Draw(CanvasDrawingSession ds, float x, float baseline, Color color) =>
            ds.DrawTextLayout(_layout!, x, baseline - _baseline, color);

        public void Dispose() => _layout?.Dispose();
    }
}
