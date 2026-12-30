namespace HQ;

internal sealed partial class MainWindow
{
    void SystemSettings()
    {
        TextBlock Section(string name, string detail)
        {
            var row = Row(40);
            row.Label(name, 4, 0, 164, 40, 24, Ink, true);
            return row.Label(detail, 174, 0, 526, 40, 19, Muted, align: TextAlignment.Right);
        }

        // Keep the buttons alive through changes so focus, scroll and tap feedback stay put.
        var choices = new List<(Button Button, Func<bool> Selected)>();
        void Selector<T>(Canvas row, T[] items, Func<T, string> label, Func<T, bool> selected, Action<T> set)
        {
            row.At(Round(Pad, 20), 0, 0, 704, 62);
            double step = 696d / items.Length;
            for (int i = 0; i < items.Length; i++)
            {
                T item = items[i];
                var button = Btn(label(item), () =>
                {
                    if (selected(item)) return;
                    set(item);
                    Apply();
                }, size: 20);
                button.CornerRadius = new(15);
                row.At(button, 5 + step * i, 5, step - 2, 52);
                choices.Add((button, () => selected(item)));
            }
        }

        Section("Style", "");
        var styles = Row(62);

        Section("Meters", "Choose at least one");
        var meters = Row(56);
        var range = Section("History", "");
        Selector(styles, Enum.GetValues<MeterStyle>(), style => style switch
        {
            MeterStyle.SplitFlap => "Split flap",
            MeterStyle.TuningScale => "Tuning scale",
            _ => style.ToString()
        }, style => _prefs.MeterStyle == style, style => _prefs.MeterStyle = style);
        Selector(Row(62), MeterRanges.Seconds, MeterRanges.Label, seconds => _prefs.MeterSeconds == seconds,
            seconds => _prefs.MeterSeconds = seconds);

        string[] names = ["CPU", "GPU + VRAM", "Network"];
        for (int i = 0; i < names.Length; i++)
        {
            int index = i;
            var button = Btn(names[i], () =>
            {
                if (_prefs.Meters[index] && _prefs.Meters.Count(on => on) == 1) return;
                _prefs.Meters[index] = !_prefs.Meters[index];
                Apply();
            }, "\uE73E", 21);
            button.CornerRadius = new(16);
            meters.At(button, 238 * i, 0, 228, 56);
            choices.Add((button, () => _prefs.Meters[index]));
        }

        Refresh();

        void Apply()
        {
            Save();
            MetersTile();
            Refresh();
            PositionPreview();
            if (Motion && _preview != null) Arrive(_preview, 6);
        }
        void Refresh()
        {
            range.Text = $"Last {MeterRanges.Description(_prefs.MeterSeconds)}";
            foreach (var (button, selected) in choices)
            {
                bool active = selected();
                bool meter = button.Parent == meters;
                string color = meter ? active ? Ink : Muted : active ? Bg : Ink;
                Restyle(button, meter ? active ? Pad : Clear : active ? Ink : Pad, color);
                button.Foreground = Brush(color);
                AutomationProperties.SetItemStatus(button, active ? "Selected" : "");
                if (button.Content is StackPanel stack && stack.Children[0] is FontIcon check)
                {
                    check.Foreground = Brush(Teal);
                    check.Show(active);
                }
            }
        }
    }
}
