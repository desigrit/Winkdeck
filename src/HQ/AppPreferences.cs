using Microsoft.UI.Windowing;

namespace HQ;

internal sealed partial class MainWindow
{
    const string StartFullLabel = "Start in full screen mode";
    const string StartFullHelp = "Fill the selected display. Press F11 to toggle between windowed and full screen";

    void AppPreferences(Canvas panel)
    {
        const int width = 1434;
        var content = panel.At(_options!, 243, 102, width, 605);
        content.Spacing = 12;
        Canvas WideRow(int height)
        {
            var row = Row(height);
            row.Width = width;
            return row;
        }
        var heading = WideRow(43);
        heading.Label("Theme", 1, 0, 300, 43, 29, Ink, true);
        heading.Label("System follows Windows", 734, 0, 700, 43, 21, Muted, align: TextAlignment.Right);
        var themes = WideRow(227);
        ThemeMode[] modes = [ThemeMode.Light, ThemeMode.Dark, ThemeMode.System];
        for (int i = 0; i < modes.Length; i++)
        {
            var mode = modes[i];
            bool selected = _prefs.Theme == mode;
            var button = themes.At(Btn($"{mode} theme" + (selected ? ", selected" : ""),
                () => ChooseTheme(mode), bg: Card), i * 484, 0, 466, 227);
            AutomationProperties.SetItemStatus(button, selected ? "Selected" : "");
            button.CornerRadius = new(25);
            button.BorderThickness = new(4);
            button.BorderBrush = Brush(selected ? Accent : Clear);
            var cell = new Canvas { Width = 434, Height = 197, IsHitTestVisible = false };
            button.Content = cell;
            if (mode != ThemeMode.Dark) cell.At(ThemeSample(false), 0, 0, 434, 145);
            if (mode != ThemeMode.Light)
            {
                var dark = cell.At(ThemeSample(true), 0, 0, 434, 145);
                if (mode == ThemeMode.System) dark.Clip = new RectangleGeometry { Rect = new(217, 0, 217, 145) };
            }
            var icon = selected ? "\uE73E" : mode == ThemeMode.Dark ? "\uE708" : mode == ThemeMode.Light ? "\uE706" : "\uE7F8";
            cell.At(Icon(icon, 23, selected ? Dark ? Accent : "805700" : Muted), 151, 154, 32, 43);
            cell.Label(mode.ToString(), 194, 154, 175, 43, 24, Ink, true);
        }

        var prefs = WideRow(200);
        prefs.At(Round(Card, 26), 0, 8, width, 192);
        prefs.Label("Companion display", 30, 12, 610, 84, 24, Ink, true);
        prefs.At(Round(EdgeColor, 0), 30, 99, width - 60, 1);
        prefs.Label(StartFullLabel, 30, 109, 1110, 40, 24, Ink, true);
        prefs.Label(StartFullHelp, 30, 147, 1190, 37, 21, Muted);
        var start = prefs.At(Switch(StartFullLabel, _prefs.FullScreen, () =>
        {
            _prefs.FullScreen = !_prefs.FullScreen;
            if (_prefs.FullScreen && PreferredDisplay(Displays()) == null)
                _prefs.Display = DisplayArea.Primary.DisplayId.Value.ToString();
            Save();
        }), width - 112, 116, 88, 74);
        AutomationProperties.SetHelpText(start, StartFullHelp);
        var displays = Displays();
        var active = PreferredDisplay(displays) ?? DisplayArea.Primary;
        string Name(DisplayArea d, int n) =>
            $"Display {n + 1}   ·   {d.OuterBounds.Width} × {d.OuterBounds.Height}" + (d.IsPrimary ? "   ·   Primary" : "");
        var selectedIndex = Math.Max(0, Array.FindIndex(displays, d => d.DisplayId.Value == active.DisplayId.Value));
        var chooser = prefs.At(Btn(Name(active, selectedIndex), () => { }, size: 22), width - 522, 24, 492, 62);
        chooser.CornerRadius = new(18);
        ((StackPanel)chooser.Content).Children.Add(Icon("\uE70D", 18, Muted));
        chooser.Named("Companion display, " + Name(active, selectedIndex));
        var list = new MenuFlyout();
        for (int i = 0; i < displays.Length; i++)
        {
            var d = displays[i];
            var item = new MenuFlyoutItem { Text = Name(d, i), MinWidth = 410, MinHeight = 56, FontSize = 20 };
            if (i == selectedIndex) item.Icon = new SymbolIcon(Symbol.Accept);
            item.Click += (_, _) =>
            {
                _prefs.Display = d.DisplayId.Value.ToString();
                Save();
                SetScreen(d, AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen);
                Settings(AppPage);
            };
            list.Items.Add(item);
        }
        chooser.Flyout = list;
        WideRow(66).At(Btn("Exit Winkdeck", Close, "\uE7E8", 21, Clear, Muted), 0, 4, 214, 56);
    }

    static Canvas ThemeSample(bool dark)
    {
        string paper = dark ? "000000" : "E1E4E9", face = dark ? "2B2E33" : "FFFFFF";
        string strong = dark ? "E9EDF2" : "454B54", soft = dark ? "707784" : "B5BCC6";
        var c = new Canvas { IsHitTestVisible = false };
        c.At(Round(paper, 15), 0, 0, 434, 145);
        c.At(Round(strong, 4), 14, 11, 49, 8);
        c.At(Round(soft, 7), 355, 8, 65, 14);
        for (int i = 0; i < 6; i++) c.At(Round(face, 10), 13 + (i % 3) * 138, 29 + (i / 3) * 56, 131, 50);
        c.At(Round(Accent, 11), 44, 44, 69, 20);
        c.At(Round("AA845E", 8), 160, 40, 53, 28);
        c.At(Round("8274A9", 8), 220, 40, 53, 28);
        c.At(Round("DA987D", 7), 300, 39, 30, 30);
        c.At(Round(strong, 4), 340, 45, 60, 7);
        c.At(Round(soft, 3), 340, 57, 39, 6);
        c.At(Round(strong, 4), 25, 96, 30, 18);
        c.At(Round(soft, 3), 25, 119, 45, 5);
        c.At(new Ellipse { Fill = Brush(Accent) }, 101, 93, 24, 24);
        c.At(Round("BED1E7", 10), 86, 107, 42, 17);
        c.Children.Add(new Polyline
        {
            Stroke = Brush(strong), StrokeThickness = 2.6,
            Points = new PointCollection { new(161, 120), new(177, 114), new(193, 116), new(202, 99), new(224, 104),
                new(232, 99), new(244, 117), new(257, 111), new(271, 114) }
        });
        c.At(new Ellipse { Fill = Brush(Accent) }, 267, 110, 8, 8);
        string[] accents = ["6EC8B1", "88B4EA", "BD98E5"];
        for (int i = 0; i < accents.Length; i++)
        {
            c.At(Round(dark ? "42474D" : "DDE0E6", 5), 300 + 38 * i, 94, 33, 32);
            c.At(Round(accents[i], 3), 300 + 38 * i, 108 + 5 * i, 33, 18 - 5 * i);
        }
        return c;
    }
}
