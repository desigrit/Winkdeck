namespace HQ;

internal sealed partial class MainWindow
{
    Canvas? _detailHost;
    Border? _detailPopup;
    SystemFace? _detailFace;
    TextBlock? _detailLabel, _detailApp, _detailAmount;
    Button? _detailSource;
    ResourceKind _detailKind;
    bool _peak;
    readonly List<Button> _snapshotButtons = [];

    static string ResourceName(ResourceKind kind) => kind switch
    {
        ResourceKind.Cpu => "CPU", ResourceKind.Gpu => "GPU",
        ResourceKind.Vram => "VRAM", _ => "Network"
    };

    static Button HitArea(string name, Action action, bool shade = true)
    {
        var button = Btn(name, action, bg: Clear, iconOnly: true);
        button.Resources["ButtonBackgroundPointerOver"] = Brush(shade ? "07FFFFFF" : Clear);
        button.Resources["ButtonBackgroundPressed"] = Brush(shade ? "0DFFFFFF" : Clear);
        button.CornerRadius = new(18);
        return button;
    }

    void AddResourceTargets(Canvas c, Box box)
    {
        bool[] enabled = _prefs.Meters;
        bool cpu = enabled[0], gpu = enabled[1], net = enabled[2];
        double w = box.Width, y = _compact ? 0 : 58, h = box.Height - y;
        double margin = w < 420 ? 18 : 24;
        ResourceKind[] ids = cpu ? gpu ? [ResourceKind.Cpu, ResourceKind.Gpu, ResourceKind.Vram] :
            [ResourceKind.Cpu] : gpu ? [ResourceKind.Gpu, ResourceKind.Vram] : [];
        void Target(ResourceKind kind, double left, double top, double width, double height)
        {
            Button tap = null!;
            // Tide draws its own rounded meters. Keep the larger touch target
            // invisible even while pressed, including in the caption strip.
            var tide = _prefs.MeterStyle == MeterStyle.Tide ? _systemFace : null;
            tap = HitArea("Open " + ResourceName(kind), () => OpenResource(kind, tap), shade: tide == null);
            if (tide != null)
            {
                tap.PointerEntered += (_, e) =>
                {
                    if (!e.Pointer.IsInContact) tide.Hover(kind, true);
                };
                tap.PointerExited += (_, _) => tide.Hover(kind, false);
                tap.PointerCanceled += (_, _) => tide.Hover(kind, false);
            }
            c.At(tap, left, top + y, width, height);
        }
        void NetworkHit(double left, double top, double width, double height) =>
            Target(ResourceKind.Network, left, top, width, height);

        if (ids.Length == 0) { NetworkHit(0, 0, w, h); return; }
        double footer = net ? Math.Clamp(h * .29, 55, 91) : 0;
        double body = _compact ? h : h - footer, end = w;
        switch (_prefs.MeterStyle)
        {
            case MeterStyle.TuningScale:
                double split = _compact ? gpu ? net ? w * .50 : w * .68 : net ? w * .65 : w : w;
                double top = _compact || !gpu && !net ? h : h - Math.Clamp(h * .4, 75, 126);
                if (cpu) Target(ResourceKind.Cpu, 0, 0, split, gpu ? top / 2 : top);
                if (gpu) Target(ResourceKind.Gpu, 0, cpu ? top / 2 : 0, split, cpu ? top / 2 : top);
                double x = _compact ? split : 0, row = _compact ? 0 : top;
                if (gpu)
                {
                    double part = (w - x) * (net ? .46 : 1);
                    Target(ResourceKind.Vram, x, row, part, h - row);
                    x += part;
                }
                if (net) NetworkHit(x, row, w - x, h - row);
                return;
            case MeterStyle.Ridgelines:
                if (_compact && net) end = w / 2;
                for (int i = 0; i < ids.Length; i++) Target(ids[i], 0, i * body / ids.Length, end, body / ids.Length);
                break;
            case MeterStyle.Classic when _compact:
                double slot = (w + 12) / enabled.Count(on => on);
                if (cpu) Target(ResourceKind.Cpu, 0, 0, slot - 12, h);
                if (gpu)
                {
                    Target(ResourceKind.Gpu, cpu ? slot : 0, 0, slot - 12, h / 2);
                    Target(ResourceKind.Vram, cpu ? slot : 0, h / 2, slot - 12, h / 2);
                }
                if (net) NetworkHit(w - slot + 12, 0, slot - 12, h);
                return;
            default:
                double inset = margin, gap = 0;
                if (_prefs.MeterStyle == MeterStyle.Tide)
                {
                    inset = _compact ? 6 : margin;
                    gap = 10;
                    if (_compact && net) end = w - Math.Min(w / 2, 392);
                }
                else if (_prefs.MeterStyle == MeterStyle.SplitFlap)
                {
                    inset = 7;
                    if (_compact && net) end = w * ids.Length / (ids.Length + 3);
                    else if (net) body = h * .52;
                }
                else if (net) body = h - 18 - Math.Clamp(box.Height * .225, w < 445 ? 64 : 54, 100);
                double cell = (end - 2 * inset + gap) / ids.Length;
                for (int i = 0; i < ids.Length; i++) Target(ids[i], inset + i * cell, 0, cell - gap, body);
                break;
        }
        if (net)
        {
            if (_compact) NetworkHit(end, 0, w - end, h);
            else NetworkHit(0, body, w, h - body);
        }
    }

    void OpenResource(ResourceKind kind, Button source)
    {
        if (_draft != null || !_boxes.TryGetValue(5, out var box)) return;
        ClearResourceView();
        _systemFace?.Hover(kind, false);
        _detailSource = source;
        _detailKind = kind;
        _peak = false;
        var host = _detailHost = new Canvas();
        double w = box.Width, h = box.Height;
        if (_compact)
        {
            double cx = box.X + Canvas.GetLeft(source) + source.Width / 2;
            var area = Layout.SystemPopup(_boxes, cx);
            w = area.Width - 2;
            h = area.Height - 2;
            _detailPopup = _board.At(new Border
            {
                Background = Brush(Card), BorderBrush = Brush(EdgeColor), BorderThickness = new(1),
                CornerRadius = new(32), Child = host
            }, area.X, area.Y, area.Width, area.Height);
            host.Width = w;
            host.Height = h;
            Canvas.SetZIndex(_detailPopup, 15);
        }
        else
        {
            _systemFace?.AllowMotion(false);
            foreach (var child in _panels[5].Children) child.Show(false);
            _panels[5].At(host, 0, 0, w, h);
        }

        var back = host.At(Btn(ResourceName(kind), () => CloseResource(), "\uE76B", 22, Clear, Muted), 16, 7,
            kind == ResourceKind.Network ? 132 : kind == ResourceKind.Vram ? 106 : 89, 52);
        back.Named("Back to System");
        if (back.Content is StackPanel title) title.Spacing = 5;
        AddHistoryButton(host, w);

        _detailFace = new(host, CardSurface(), MeterStyle.Tide, false, _prefs.Meters);
        _detailFace.AllowMotion(SystemMotion);
        double divider = h - SystemFace.DetailFooter((float)h);
        host.At(HitArea("Return to System", () => CloseResource(), shade: false), 10, 60, w - 20, divider - 60);
        double inset = w < 420 ? 18 : 24;
        host.At(Round(EdgeColor, 0), inset, divider, w - 2 * inset, 1);
        double cy = (divider + h) / 2 - 1;
        double scale = Math.Clamp(Math.Min(w / 440, h / 294), .84, 1.13);
        double width = 150 * scale, height = Math.Max(44, 43 * scale), left = w - inset - width;
        var caption = host.At(new Canvas(), inset, cy - 24, left - inset - 10, 48);
        _detailLabel = caption.Label("", 0, 0, caption.Width, 21, 15 * scale, Muted);
        _detailApp = caption.Label("", 0, 19, caption.Width, 29, 21 * scale, Ink, true).Tabular();
        string accent = kind == ResourceKind.Gpu ? Dark ? "AFC5FF" : Blue : Dark ? "A1EACA" : Teal;
        _detailAmount = caption.Label("", 0, 21, caption.Width, 27, 18 * scale, accent, true).Tabular();
        host.At(Round(Dark ? "414448" : "E2E5EA", height / 2), left, cy - height / 2, width, height);
        var thumb = host.At(Round(Dark ? "EFF1F3" : "FFFFFF", height / 2), left + 3, cy - height / 2 + 3,
            width / 2 - 3, height - 6);
        void Select(bool peak)
        {
            if (_peak == peak) return;
            _peak = peak;
            var slide = new TranslateTransform { X = peak ? thumb.Width : 0 };
            thumb.RenderTransform = slide;
            if (SystemMotion) Animate(slide, "X", peak ? 0 : thumb.Width, slide.X, 185);
            Highlight();
            RefreshResource(_metrics.Window(_prefs.MeterSeconds), true);
            if (SystemMotion) Arrive(caption, peak ? 12 : -12);
        }
        void Highlight()
        {
            for (int i = 0; i < _snapshotButtons.Count; i++)
            {
                var button = _snapshotButtons[i];
                bool on = (i == 1) == _peak;
                ((TextBlock)button.Content).Foreground = Brush(on ? "202226" : Ink);
                AutomationProperties.SetItemStatus(button, on ? "Selected" : "");
            }
        }
        foreach (bool peak in new[] { false, true })
        {
            var name = peak ? "Peak" : "Now";
            var button = HitArea(name, () => Select(peak));
            button.Content = Text(name, 17 * scale, Ink, true);
            host.At(button, left + (peak ? width / 2 : 0), cy - height / 2, width / 2, height);
            _snapshotButtons.Add(button);
        }
        Highlight();
        RefreshResource(_metrics.Window(_prefs.MeterSeconds), true);
        if (SystemMotion)
        {
            if (!_compact) ExpandResource(host, source);
            Arrive(host);
        }
        back.Focus(FocusState.Programmatic);
    }

    // Expand a quiet background from the selected target, keeping the text at
    // native resolution. The brush disappears after the first transition.
    static void ExpandResource(Canvas host, Button source)
    {
        var wash = host.At(Round(Dark ? "303539" : "EAEDF0", 30), 0, 0, host.Width, host.Height);
        wash.IsHitTestVisible = false;
        Canvas.SetZIndex(wash, -1);
        var grow = new CompositeTransform();
        wash.RenderTransform = grow;
        Animate(grow, "ScaleX", source.Width / host.Width, 1, 265);
        Animate(grow, "ScaleY", source.Height / host.Height, 1, 265);
        Animate(grow, "TranslateX", Canvas.GetLeft(source), 0, 265);
        Animate(grow, "TranslateY", Canvas.GetTop(source), 0, 265);
        Animate(wash, "Opacity", 1, 0, 265);
    }

    void RefreshResource(Metrics[] history, bool change)
    {
        if (_detailFace == null || _detailHost == null) return;
        int seconds = _prefs.MeterSeconds;
        var sample = (_peak ? _metrics.Peak(_detailKind, seconds) : _metrics.Latest) ?? SystemFace.Unavailable;
        var network = _detailKind == ResourceKind.Network;
        _detailFace.UpdateDetail(_detailKind, sample, history, seconds, _peak, change, network ? _metrics.Transferred(seconds) : null);
        var top = _detailKind switch
        {
            ResourceKind.Cpu => sample.Processor?.Top,
            ResourceKind.Gpu => sample.Graphics?.Top,
            ResourceKind.Network => sample.NetworkApp,
            _ => null
        };
        bool memory = _detailKind == ResourceKind.Vram;
        string label = memory ? "Shared memory" : "Top app";
        if (_peak && sample != SystemFace.Unavailable && _metrics.Latest != null)
        {
            int age = (int)(_metrics.Latest.At - sample.At).TotalSeconds;
            label += age >= 3600 ? $" · {age / 3600}h ago" : age >= 60 ? $" · {age / 60}m ago" : $" · {age}s ago";
        }
        _detailLabel!.Text = label;
        _detailApp!.Text = memory ? sample.Graphics?.Shared is double n && double.IsFinite(n) ?
            FormattableString.Invariant($"{n:0.0} G") : "N/A" : top?.Name ?? "N/A";
        _detailAmount!.Text = top == null ? "" : network ? top.Value >= 1000
            ? $"{Rate(top.Value / 1000)} Gbps" : $"{Rate(top.Value)} Mbps" : Percent(top.Value);
        var size = new Size(double.PositiveInfinity, 44);
        _detailAmount.Measure(size);
        _detailApp.Measure(size);
        // Label() gives the enclosing Grid a width. The inner TextBlock uses
        // Auto (NaN), which would silently disable the clamp for long names.
        double room = ((Grid)_detailLabel.Parent).Width;
        var appBox = (Grid)_detailApp.Parent;
        var amountBox = (Grid)_detailAmount.Parent;
        double valueWidth = Math.Ceiling(_detailAmount.DesiredSize.Width);
        appBox.Width = Math.Clamp(_detailApp.DesiredSize.Width + 2, 0, Math.Max(0, room - valueWidth - 7));
        Canvas.SetLeft(amountBox, appBox.Width + 6);
        amountBox.Width = valueWidth + 1;
    }

    void ClearResourceView()
    {
        if (_detailHost == null) return;
        _detailFace?.Dispose();
        if (_detailPopup != null) _board.Children.Remove(_detailPopup);
        else
        {
            _panels[5].Children.Remove(_detailHost);
            foreach (var child in _panels[5].Children) child.Show(true);
        }
        _snapshotButtons.Clear();
        _detailHost = null; _detailPopup = null; _detailFace = null;
        _detailLabel = _detailApp = _detailAmount = null;
        _detailSource = null;
        _peak = false;
    }
    void CloseResource(bool focus = true)
    {
        var source = _detailSource;
        ClearResourceView();
        _systemFace?.AllowMotion(SystemMotion);
        UpdateMeters(false);
        if (SystemMotion && !_compact) Arrive(_panels[5], -12);
        if (focus) source?.Focus(FocusState.Programmatic);
    }
}
