using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Hosting;
using System.Numerics;

namespace HQ;

internal sealed partial class MainWindow
{
    // Inspector pages use the tile IDs, including direct links from the dashboard.
    const int CaptionPage = 0, HomePage = 1, MediaPage = 2, WeatherPage = 4, SystemPage = 5,
        AzurePage = Layout.Azure, AppPage = Layout.Count, GarminPage = AppPage + 1;
    Canvas? _settings, _tileHeader, _preview;
    int _page, _searchId, _lastTile = SystemPage;
    StackPanel? _options;
    ModelStatus[] _modelInfo = [];
    bool _readingCatalog, _catalogFailed;
    string? _shownDevice;
    Button? _previewStop;
    Func<Action, bool>? _deviceGuard;
    readonly Dictionary<int, Tile> _manualSizes = [];

    void HideSettings()
    {
        if (_settings == null || _deviceGuard?.Invoke(HideSettings) == true) return;
        _deviceGuard = null; _manualSizes.Clear();
        DisposeSystemPreviews();
        _stage.Children.Remove(_settings);
        _settings = _preview = _tileHeader = null;
        _options = null; _previewStop = null; _searchId++;
        _board.Clip = null; _board.RenderTransform = null;
        PreviewScaleChanged?.Invoke();
        _board.IsHitTestVisible = true;
        PlaceNotice(); Arrive(_board);
        _bar.Children.OfType<Button>().FirstOrDefault(b => AutomationProperties.GetName(b) == "Settings")?.Focus(FocusState.Programmatic);
        Save();
    }

    void Settings(int page)
    {
        if (_draft != null || _deviceGuard?.Invoke(() => Settings(page)) == true) return;
        bool opening = _settings == null, switched = _page != page;
        if (opening)
        {
            CloseQuickPanel();
            if (_dimming) SetDimmer(false);
            if (_detailHost != null) CloseResource();
            if (_palette != null) { _palette = null; LightsTile(); }
            _board.IsHitTestVisible = false;
            foreach (var frame in _frames) frame.RenderTransform = null;
        }
        else _stage.Children.Remove(_settings!);
        DisposeSystemPreviews();
        _deviceGuard = null; _preview = _tileHeader = null;
        _searchId++;
        _page = page;
        if (page != AppPage) _lastTile = page;
        var panel = _settings = _stage.At(new Canvas
        {
            Background = Brush(Clear), TabFocusNavigation = KeyboardNavigationMode.Cycle
        }, 0, 0, 1920, 720);
        SettingsMark(panel, opening);
        panel.Label("Settings", 98, 11, 320, 70, 39, Ink, true);
        panel.At(Round(Dark ? "1D1F23" : Card, 36), 722, 12, 476, 70);
        void Tab(string title, int destination, double x, double width)
        {
            bool selected = page == destination;
            var tab = panel.At(Btn(title, () => { if (!selected) Settings(destination); }, size: 23,
                bg: selected ? Pad : Clear, color: selected ? Ink : Muted), x, 18, width, 58);
            tab.CornerRadius = new(29);
            AutomationProperties.SetItemStatus(tab, selected ? "Selected" : "");
        }
        Tab("Tiles", _lastTile, 728, 160);
        Tab("App preferences", AppPage, 894, 298);
        _previewStop = panel.At(Btn("Stop captions", StopListening, "\uE71A", 21, Pad), 1438, 16, 240, 62);
        _previewStop.Show(Listening);
        var done = panel.At(Btn("Done", HideSettings, "\uE73E", 25, Accent, Black), 1716, 14, 172, 66);
        done.CornerRadius = new(33);
        _options = new StackPanel { Spacing = 9, Padding = new(0, 3, 0, 14) };
        if (page == AppPage) AppPreferences(panel);
        else if (page == GarminPage)
        {
            TileRail(panel);
            GarminSettings(panel);
        }
        else
        {
            TileRail(panel);
            panel.At(Round(Card, 30), 402, 108, 778, 582);
            _tileHeader = panel.At(new Canvas(), 436, 129, 710, 151);
            TileHeader(page);
            _preview = panel.At(new Canvas { Background = Brush(Clear) }, 1214, 108, 674, 582);
            _preview.Tapped += (_, e) =>
            {
                if (_page != CaptionPage || !Listening || _stopButton is not { } stop) return;
                var p = e.GetPosition(stop);
                if (p.X >= 0 && p.X < stop.ActualWidth && p.Y >= 0 && p.Y < stop.ActualHeight)
                {
                    e.Handled = true; StopListening();
                }
            };
            panel.At(Scroll(_options), 436, 286, 733, 385);
            switch (page)
            {
                case CaptionPage: CaptionSettings(); break;
                case HomePage: LightSettings(); break;
                case MediaPage: MediaSettings(); break;
                case Layout.Shelly: PlugSettings(); break;
                case WeatherPage: WeatherSettings(); break;
                case SystemPage: SystemSettings(); break;
                case Layout.GitHub: GitHubSettings(); break;
                case AzurePage: AzureSettings(); break;
            }
        }
        PlaceNotice();
        PositionPreview();
        if (opening) Arrive(panel);
        else if (switched) Arrive(_options);
        // Keyboard navigation stays inside the visible settings surface.
        var target = page == AppPage ? "App preferences" : InspectorTitle(page);
        panel.Children.OfType<Button>().First(b => AutomationProperties.GetName(b) == target)
            .Focus(FocusState.Programmatic);
    }

    static string InspectorTitle(int id) => id == GarminPage ? "Garmin" : Layout.Titles[id];
    static FrameworkElement TileIcon(int id, string color) => id switch
    {
        CaptionPage => Wave(false, color),
        HomePage => CardHeader.Symbol(Mark.Bulb, color),
        MediaPage => Icon("\uE8D6", 27, color),
        Layout.Shelly => CardHeader.Symbol(Mark.Plug, color),
        WeatherPage => Icon("\uE706", 27, color),
        SystemPage => Art(new MotionArt.SystemMeter { Color_FFFFFF = Brush(color).Color }, 28, 28),
        Layout.GitHub => CardHeader.Symbol(Mark.Branch, color),
        AzurePage => CardHeader.Symbol(Mark.Cloud, color),
        GarminPage => Icon("\uE787", 26, color),
        _ => throw new ArgumentOutOfRangeException(nameof(id))
    };

    void TileRail(Canvas panel)
    {
        panel.At(Round(Dark ? "1D1F23" : Card, 30), 30, 108, 346, 582);
        int slot = 0;
        foreach (int id in Layout.Order(_prefs.Tiles).Append(GarminPage))
        {
            bool selected = _page == id;
            bool enabled = id == GarminPage || _prefs.Tiles[id].Enabled;
            var option = panel.At(Btn(InspectorTitle(id), () => { if (!selected) Settings(id); },
                bg: selected ? Pad : Clear), 42, 122 + 62 * slot++, 322, 58);
            option.CornerRadius = new(19);
            string tint = Dark ? Accent : "865C00";
            var cell = new Canvas { Width = 322, Height = 58, IsHitTestVisible = false };
            cell.At(TileIcon(id, selected ? tint : Muted), 21, 15, 28, 28);
            cell.Label(InspectorTitle(id), 67, 0, 212, 58, 24, enabled || selected ? Ink : Muted, selected);
            if (selected) cell.At(new Ellipse { Fill = Brush(tint) }, 291, 24, 10, 10);
            else if (!enabled) cell.At(Icon("\uED1A", 19, Muted), 283, 14, 26, 30);
            option.Content = cell;
            AutomationProperties.SetItemStatus(option, selected ? "Selected" : enabled ? "" : "Hidden");
        }
    }

    // Show only the actual selected card. The clip is in dashboard coordinates
    // and is transformed with the card, so no snapshot, second feed or polling is needed.
    void PositionPreview()
    {
        _board.RenderTransform = null;
        _board.Clip = new RectangleGeometry { Rect = new(0, 0, 0, 0) };
        if (_preview is not { } pane) { PreviewScaleChanged?.Invoke(); return; }
        pane.Children.Clear();
        DisposeSystemPreviews();
        if (!_boxes.TryGetValue(_page, out var b))
        {
            PreviewScaleChanged?.Invoke();
            pane.At(TileIcon(_page, Muted), 310, 214, 54, 54);
            pane.Label("Hidden from dashboard", 0, 285, 674, 52, 27, Ink, true, TextAlignment.Center);
            pane.Label("Turn on " + Layout.Titles[_page] + " to see a live preview.", 0, 340, 674, 40, 21, Muted, align: TextAlignment.Center);
            return;
        }
        bool strip = _page == SystemPage && !_compact;
        double area = strip ? 402 : 545;
        double scale = Math.Min(1.42, Math.Min(660d / b.Width, (area - 54) / b.Height));
        double top = (area - b.Height * scale + 54) / 2;
        _board.Clip = new RectangleGeometry { Rect = new(b.X, b.Y, b.Width, b.Height) };
        _board.RenderTransform = new CompositeTransform
        {
            ScaleX = scale, ScaleY = scale,
            TranslateX = Canvas.GetLeft(pane) + (674 - b.Width * scale) / 2 - b.X * scale,
            TranslateY = Canvas.GetTop(pane) + top - b.Y * scale
        };
        PreviewScaleChanged?.Invoke();
        pane.Label("Live preview", 8, top - 53, 345, 42, 23, Muted, true);
        var tile = _prefs.Tiles[_page];
        string size = tile.Manual ? "Manual" : new[] { "Small", "Medium", "Large" }[tile.Size];
        pane.Label(_page == SystemPage && _compact ? "During live captions" : size, 355, top - 53, 312, 42, 21, Muted, align: TextAlignment.Right);
        if (!strip) return;
        pane.Label("During live captions", 8, 427, 550, 43, 23, Muted, true);
        var host = new Canvas { Width = 1408 - Layout.StripControls, Height = 96 };
        var bar = pane.At(new Viewbox { Child = host, IsHitTestVisible = false }, 7, 483, 660, 71);
        bar.Named("System top bar preview");
        SystemPreview(host, _prefs.MeterStyle, true);
    }

    void SettingsMark(Canvas panel, bool opening)
    {
        var face = new Canvas { Width = 128, Height = 128 };
        var source = new BitmapImage(new Uri("ms-appx:///Winkdeck-face.png"));
        face.At(new Image { Source = source }, 0, 0, 128, 128);
        var features = face.At(new Canvas
        {
            RenderTransform = new RotateTransform { CenterX = 64, CenterY = 64, Angle = -10 }
        }, 0, 0, 128, 128);
        var eye = features.At(Round(Accent, 8), 34, 46, 16, 36);
        var mark = panel.At(new Viewbox { Child = face, IsHitTestVisible = false }, 26, 17, 56, 56);
        if (!opening || !CardMotion) return;
        mark.Loaded += (_, _) =>
        {
            Bounce(mark);
            var visual = ElementCompositionPreview.GetElementVisual(eye);
            visual.CenterPoint = new Vector3(8, 18, 0);
            var wink = visual.Compositor.CreateVector3KeyFrameAnimation();
            wink.InsertKeyFrame(0, Vector3.One);
            wink.InsertKeyFrame(.5f, new Vector3(1.55f, .22f, 1));
            wink.InsertKeyFrame(1, Vector3.One);
            wink.DelayTime = TimeSpan.FromMilliseconds(185);
            wink.Duration = TimeSpan.FromMilliseconds(266);
            visual.StartAnimation("Scale", wink);
        };
    }

    Canvas Row(double height = 62)
    {
        var row = new Canvas { Width = 710, Height = height, HorizontalAlignment = HorizontalAlignment.Left };
        _options!.Children.Add(row); return row;
    }
    TextBlock Hint(string message, bool title = false)
    {
        var t = Text(message, title ? 24 : 20, title ? Ink : Muted, title);
        t.TextWrapping = TextWrapping.Wrap; t.Margin = new(3, title ? 8 : 0, 20, 4);
        _options!.Children.Add(t); return t;
    }
    void TileHeader(int id)
    {
        var row = _tileHeader!;
        row.Children.Clear();
        var t = _prefs.Tiles[id];
        string title = Layout.Titles[id];
        row.At(TileIcon(id, Muted), 2, 13, 32, 32);
        row.Label(title, 50, 0, 510, 58, 32, Ink, true);
        row.Label("Size", 3, 71, 135, 60, 23, Ink, true);
        if (t.Manual)
        {
            var normal = Layout.Arrange(_prefs.Tiles, pins: _prefs.Pins.Count);
            string details = normal.TryGetValue(id, out var b) ? $"Manual  ·  {b.Width} × {b.Height}" : "Manual";
            row.Label(details, 92, 71, 229, 60, 19, Teal, true).Tabular();
        }
        else if (_manualSizes.TryGetValue(id, out var old))
        {
            var undo = row.At(Btn("Undo", () =>
            {
                _prefs.Tiles[id] = old with { Enabled = t.Enabled, Position = t.Position };
                _manualSizes.Remove(id); Relayout(); Save(); TileHeader(id);
            }, "\uE7A7", 19, Clear, Teal), 179, 73, 130, 56);
            undo.Named("Restore " + title + " manual size");
        }
        row.At(Round(Pad, 20), 330, 70, 374, 62);
        var presets = new List<Button>();
        for (int j = 0; j < 3; j++)
        {
            int n = j; bool selected = !t.Manual && t.Size == n;
            var preset = Btn(new[] { "S", "M", "L" }[j], () =>
            {
                if (selected) return;
                if (t.Manual) _manualSizes[id] = t with { };
                t.Preset(n); Relayout(); Save(); TileHeader(id);
            }, size: 22, bg: selected ? Ink : Pad, color: selected ? Bg : Ink);
            preset.Named(title + " " + new[] { "small", "medium", "large" }[j]);
            preset.CornerRadius = new(15);
            preset.Resources["ButtonBackgroundDisabled"] = Brush(selected ? Muted : Pad);
            preset.Resources["ButtonForegroundDisabled"] = Brush(selected ? Bg : Muted);
            AutomationProperties.SetItemStatus(preset, selected ? "Selected" : "");
            preset.IsEnabled = t.Enabled;
            presets.Add(row.At(preset, 335 + 122 * j, 75, 120, 52));
        }
        row.At(Switch("Show " + title, t.Enabled, () =>
        {
            var tile = _prefs.Tiles[id];
            tile.Enabled = !tile.Enabled;
            foreach (var preset in presets) preset.IsEnabled = tile.Enabled;
            if (id == CaptionPage && !tile.Enabled)
            {
                _modelRequest = false;
                if (_speech.Buffer.Live) StopListening();
            }
            _palette = null;
            if (tile.Enabled && id == WeatherPage) Wake(_weatherSignal);
            if (tile.Enabled && id == MediaPage) WakeMedia();
            if (tile.Enabled && id == Layout.GitHub) { Wake(_gitSignal); Wake(_allowanceSignal); }
            if (id == AzurePage) AzureVisibility(tile.Enabled);
            Relayout(); Save();
            if (id == AzurePage) Settings(id);
        }), 630, 0, 80, 58);
        row.At(Round(EdgeColor, 0), 2, 149, 702, 1);
    }
    static void Disclosure(Button toggle, bool expanded, params UIElement[] details)
    {
        void Display()
        {
            foreach (var element in details) element.Show(expanded);
            if (toggle.Content is StackPanel stack && stack.Children[0] is FontIcon icon)
                icon.Glyph = expanded ? "\uE70E" : "\uE70D";
            AutomationProperties.SetItemStatus(toggle, expanded ? "Expanded" : "Collapsed");
        }
        Display();
        toggle.Click += (_, _) => { expanded = !expanded; Display(); };
    }

    void LightSettings()
    {
        if (_prefs.HueKey.Length == 0) { HueSettings(); return; }
        var head = Row(56);
        var pins = head.Label($"Favorites   ·   {_prefs.Pins.Count} pinned", 3, 0, 411, 56, 24, Ink, true);
        var bridge = head.At(Btn("Hue Bridge", () => { }, "\uE70D", 20), 490, 0, 213, 55);
        HueSettings(bridge);
        if (_home.Lights.Length == 0) Hint("Waiting for the Bridge to report lights and rooms.");
        foreach (var lamp in _home.Lights)
        {
            var row = Row(59); bool pinned = _prefs.Pins.Contains(lamp.Key);
            row.Label(lamp.Name, 4, 0, 378, 58, 23, Ink, true);
            row.Label(lamp.Key.StartsWith("groups/") ? "Group" : "Light", 390, 0, 95, 58, 18, Muted);
            Button? button = null;
            void Paint()
            {
                if (button != null) row.Children.Remove(button);
                button = row.At(Btn(pinned ? "Pinned" : "Pin", () =>
                {
                    if (pinned) _prefs.Pins.Remove(lamp.Key); else _prefs.Pins.Add(lamp.Key);
                    pinned = !pinned; Save(); _palette = null; _lampPage = 0; Relayout();
                    pins.Text = $"Favorites   ·   {_prefs.Pins.Count} pinned"; Paint();
                }, pinned ? "\uE73E" : "\uE718", 20, pinned ? Ink : Pad, pinned ? Bg : Ink), 530, 1, 171, 54);
            }
            Paint();
        }
    }

    void HueSettings(Button? toggle = null)
    {
        var settings = _settings;
        var title = Hint("Philips Hue Bridge", true);
        var help = Hint("Press the round button on your Bridge, then tap Pair.");
        var line = Row();
        var ip = line.At(Field("Bridge IPv4 address", _prefs.Bridge), 0, 2, 520, 55);
        var message = Text(_hueOffline ? "Bridge offline. Check the address and pair again." : "", 19, Muted);
        message.TextWrapping = TextWrapping.Wrap; message.Show(_hueOffline);
        var pair = Btn("Pair", () => { }, size: 22, bg: Ink, color: Bg);
        line.At(pair, 538, 2, 164, 55);
        pair.Click += async (_, _) =>
        {
            pair.IsEnabled = false;
            try
            {
                string address = Lan.Host(ip.Text);
                var result = await Hue.Pair(address, Lifetime);
                if (_closed || _settings != settings) return;
                if (_prefs.Certificate != result.Certificate) _prefs.Pins.Clear();
                _prefs.Bridge = address; _prefs.HueKey = Preferences.Protect(result.Key); _prefs.Certificate = result.Certificate;
                _hueOffline = false; ConnectHue(); Save(); Relayout(); if (_page == HomePage && _settings != null) Settings(HomePage);
                Notice("Bridge paired. Choose the favorites to show.");
            }
            catch (Exception e)
            {
                message.Text = e is ArgumentException or InvalidOperationException ? e.Message : "Couldn’t pair. Check the Bridge address and press its button again.";
                message.Show(true);
            }
            finally { pair.IsEnabled = true; }
        };
        var status = new Grid { Children = { message } };
        _options!.Children.Add(status);
        if (toggle != null) Disclosure(toggle, _hueOffline, title, help, line, status);
    }
    void WeatherSettings()
    {
        Hint("Temperature", true);
        var choices = Row();
        for (int i = 0; i < 2; i++)
        {
            bool us = i == 0, selected = _prefs.Fahrenheit == us;
            choices.At(Btn(us ? "Fahrenheit  °F" : "Celsius  °C", () =>
            {
                if (_prefs.Fahrenheit != us) { _prefs.Fahrenheit = us; RefreshWeather(); Settings(WeatherPage); }
            }, size: 21, bg: selected ? Ink : Pad, color: selected ? Bg : Ink), i * 243, 0, 231, 58);
        }
        Hint(_prefs.Location?.Name ?? "Forecast location", true);
        var line = Row();
        var query = line.At(Field("City or postal code", ""), 0, 0, 521, 56);
        var status = Hint("");
        status.Show(false);
        var results = new StackPanel { Spacing = 6 }; _options!.Children.Add(results);
        async Task Search()
        {
            status.Show(true);
            if (query.Text.Trim().Length < 2) { status.Text = "Enter at least two characters."; return; }
            int request = ++_searchId;
            results.Children.Clear(); status.Text = "Searching…";
            try
            {
                var places = await Forecast.Search(query.Text, Lifetime);
                if (request != _searchId || _closed) return;
                status.Text = places.Length == 0 ? "No results. Try a nearby city." : "Select the location for your forecast.";
                foreach (var place in places)
                {
                    var result = Btn(place.Name, () =>
                    {
                        _prefs.Location = place; RefreshWeather(); Settings(WeatherPage);
                    }, size: 20);
                    result.Height = 56; results.Children.Add(result);
                }
            }
            catch { if (request == _searchId) status.Text = "Couldn’t reach Open-Meteo. Check your connection and try again."; }
        }
        line.At(Btn("Search", () => _ = Search(), size: 21, bg: Ink, color: Bg), 538, 0, 164, 56);
        query.KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter) _ = Search(); };
        Row().At(Btn("Weather and location data by Open-Meteo", async () => await Launcher.LaunchUriAsync(new Uri("https://open-meteo.com/en/licence")), "\uE8A7", 18, Clear, Teal), 0, 0, 395, 50);
    }
    PasswordBox Password(string label, string current)
    {
        var field = new PasswordBox { Password = Preferences.Reveal(current), PlaceholderText = label, FontSize = 21, CornerRadius = new(14), Padding = new(14, 9, 12, 8), VerticalContentAlignment = VerticalAlignment.Center };
        field.Named(label); return field;
    }
    Action GuardEdits(Func<bool> dirty)
    {
        Action? leave = null;
        var warning = _settings!.Label("Unsaved edits", 279, 18, 199, 55, 20, Ink, true, TextAlignment.Right);
        var discard = _settings!.At(Btn("Discard", () =>
        {
            _deviceGuard = null; leave?.Invoke();
        }, size: 20, bg: Pad), 493, 18, 154, 55);
        void Warning(bool visible) { warning.Show(visible); discard.Show(visible); }
        Warning(false);
        _deviceGuard = next =>
        {
            if (!dirty()) return false;
            leave = next; Warning(true); return true;
        };
        return () => { leave = null; Warning(false); };
    }

    void PlugSettings()
    {
        Hint("Connection", true);
        Hint("Enter the plug’s local address and, if required, its sign-in details.");
        var line = Row();
        var ip = line.At(Field("Plug IPv4 address", _prefs.Plug), 0, 0, 411, 56);
        var user = line.At(Field("Username", _prefs.PlugUser), 425, 0, 276, 56);
        var auth = Row();
        var password = auth.At(Password("Plug password", _prefs.PlugPassword), 0, 0, 411, 56);
        var result = Hint("Drag across the power graph to inspect the last hour.");
        var savedPlug = (ip.Text, user.Text, password.Password);
        var saved = GuardEdits(() => savedPlug != (ip.Text.Trim(), user.Text.Trim(), password.Password));
        Button? connect = null;
        async Task Pair()
        {
            connect!.IsEnabled = false;
            result.Text = "Checking the plug…";
            try
            {
                string host = Lan.Host(ip.Text), name = user.Text.Trim(), secret = password.Password;
                using var test = new Shelly(host, name, secret);
                double reading = await test.Watts(Lifetime);
                if (_closed || connect.Parent != auth || _page != Layout.Shelly || _settings == null || auth.Parent != _options) return;
                if (_prefs.Plug != host) { _history = new(); _lastGood = default; }
                _prefs.Plug = host; _prefs.PlugUser = name; _prefs.PlugPassword = Preferences.Protect(secret);
                ConnectShelly(); Save(); PowerTile();
                savedPlug = (host, name, secret); saved();
                result.Text = $"Plug connected   ·   {reading:0.#} W";
            }
            catch (Exception e) { result.Text = e is ArgumentException ? e.Message : "Could not read watts. Check the address, password and plug model."; }
            finally { connect.IsEnabled = true; }
        }
        connect = auth.At(Btn("Test and save", () => _ = Pair(), size: 21, bg: Ink, color: Bg), 425, 0, 276, 56);
    }

    void MediaSettings()
    {
        Hint("VLC local controls", true);
        Hint("Windows chooses the active player. If VLC is missing, enable its local web interface and enter its port and password.");
        var v = Row();
        var port = v.At(Field("Port", _prefs.VlcPort.ToString()), 0, 0, 121, 56);
        var pass = v.At(Password("VLC password", _prefs.VlcPassword), 134, 0, 373, 56);
        var vlc = Hint("Clear the password and save to disable local VLC controls.");
        var savedVlc = (port.Text, pass.Password);
        var saved = GuardEdits(() => savedVlc != (port.Text, pass.Password));
        v.At(Btn("Save", () =>
        {
            if (!int.TryParse(port.Text, out int n) || n is < 1 or > 65535) { vlc.Text = "Enter a port between 1 and 65535."; return; }
            _prefs.VlcPort = n; _prefs.VlcPassword = Preferences.Protect(pass.Password);
            _media.ConfigureVlc(n, pass.Password); WakeMedia(); Save();
            savedVlc = (port.Text, pass.Password); saved();
            vlc.Text = pass.Password.Length > 0 ? "VLC settings saved." : "VLC local controls disabled.";
        }, size: 21, bg: Ink, color: Bg), 521, 0, 180, 56);
    }

    void GitHubSettings()
    {
        Hint("Repositories", true);
        var repo = Field("owner/repository", _prefs.GitHubRepo);
        var saved = GuardEdits(() => repo.Text.Trim() != _prefs.GitHubRepo);
        Hint("Winkdeck uses your GitHub CLI sign-in. Leave blank to follow your six most recently pushed repositories.");
        var git = Row();
        git.At(repo,0,0,500,56);
        var info = Hint("");
        info.Show(false);
        git.At(Btn("Save",() =>
        {
            info.Show(true);
            string path=repo.Text.Trim();
            if (path.Length>0 && !GitHub.Valid(path)) { info.Text="Enter owner/repository or clear the field."; return; }
            _prefs.GitHubRepo=path;
            _builds=null; _githubError=null;
            GitHubTile(); Save(); Wake(_gitSignal); saved();
            info.Text = path.Length==0 ? "Following your recent repositories." : "Following "+path+".";
        },size:21,bg:Ink,color:Bg),521,0,180,56);
        Hint("Compute allowance", true);
        if (_allowance is { } allowance && _builds?.User.Name == allowance.Login)
        {
            Hint("Enter this month’s usage from GitHub Billing to adjust the estimate.");
            var match = Row();
            var input = match.At(Field("Compute used in USD", ""), 0, 0, 323, 56);
            var note = Hint("Updates every 15 minutes. Adjustments expire each month.");
            match.At(Btn("Match billing", () =>
            {
                if (_allowance != allowance || !allowance.IsFor(_builds?.User.Name ?? "", DateOnly.FromDateTime(DateTime.UtcNow)))
                { note.Text = "Usage changed. Reopen GitHub and try again."; return; }
                if (!decimal.TryParse(input.Text.Trim(), System.Globalization.NumberStyles.AllowDecimalPoint,
                    System.Globalization.CultureInfo.InvariantCulture, out decimal used) || used < 0 || used > allowance.Limit)
                { note.Text = "Enter an amount from zero to the included allowance."; return; }
                _prefs.GitHubCompute = new(allowance.Login, allowance.Month, allowance.Measured, used);
                Save(); GitHubTile(); input.Text = ""; note.Text = "Matched to GitHub Billing for this month.";
            }, size:19, bg:Ink, color:Bg),335,0,200,56);
            match.At(Btn("Use API", () =>
            {
                _prefs.GitHubCompute = null;
                Save(); GitHubTile(); input.Text = ""; note.Text = "Using the API estimate.";
            }, size:19),547,0,154,56);
        }
        else Hint("To show remaining compute, enable GitHub and authorize billing with gh auth refresh -h github.com -s user.");
    }
    async Task ReadCatalog()
    {
        _readingCatalog = true;
        try
        {
            var token = Lifetime;
            _modelInfo = await Task.Run(() => Speech.Catalog(token), token);
            _catalogFailed = _modelInfo.Length == 0;
        }
        catch (Exception) { _catalogFailed = true; }
        finally { _readingCatalog = false; }
        if (!_closed && _settings != null && _page == CaptionPage) Settings(CaptionPage);
    }

    void CaptionSettings()
    {
        if (_modelInfo.Length == 0 && !_readingCatalog && !_catalogFailed && !App.Testing) _ = ReadCatalog();
        var head = Row(45);
        head.At(SunnoMark(), 0, 2, 41, 41);
        head.Label("Speech model", 53, 0, 305, 45, 26, Ink, true);
        head.Label("powered by Sunno", 400, 0, 303, 45, 19, SunnoText, true, TextAlignment.Right);
        _shownDevice = _speech.Buffer.Device;
        string active = _shownDevice switch { "cuda" => "Running on GPU. ", "cpu" => "Running on CPU. ", _ => "" };
        Hint(Listening ? active + "Changes apply the next time you tap Listen." :
            _readingCatalog ? "Checking downloads and estimating caption delay on this PC." :
            _modelInfo.FirstOrDefault(m => m.Recommended) is { } best ?
            $"Recommended for this PC   ·   {SpeechModels.Find(best.Id).Title}   ·   ~{Math.Max(.1, best.Lag / 1000d):0.0} s delay" :
            "Tap Listen to download your choice and start captioning.");
        // Two columns leave room for every model, including the current choice,
        // without pushing download size or latency below the fold.
        Canvas? row = null;
        int index = 0;
        foreach (var model in SpeechModels.All)
        {
            int column = index++ % 2;
            if (column == 0) row = Row(71);
            var info = _modelInfo.FirstOrDefault(s => s.Id == model.Id);
            bool selected = model.Id == _prefs.Model;
            string size = info?.Ready == true ? "Downloaded" : model.Size;
            string line = size;
            if (info != null)
            {
                var actual = _speech.CurrentModel == model.Id ? _shownDevice : null;
                string device = (actual ?? info.Device) == "cuda" ? "GPU" : "CPU";
                line += actual != null ? $"   ·   {device} in use" :
                    $"   ·   {device}   ·   ~{Math.Max(.1, info.Lag / 1000d):0.0} s delay";
            }
            var btn = Btn(model.Title, () =>
            {
                if (selected) return;
                _prefs.Model = model.Id;
                _modelRequest = false;
                Save();
                if (!Listening) CaptionsTile();
                Settings(CaptionPage);
            }, bg: selected ? SunnoPad : Pad);
            var cell = new Canvas { Width = 346, Height = 71, IsHitTestVisible = false };
            cell.Label(model.Title, 18, 5, 270, 33, 22, selected ? SunnoText : Ink, true);
            cell.Label(line, 18, 37, 318, 27, 17, Muted);
            if (selected) cell.At(Icon("\uE73E", 20, SunnoText), 299, 8, 30, 29);
            btn.Content = cell; btn.CornerRadius = new(17);
            btn.Named($"{model.Title}, {size}" + (selected ? ", selected" : ""));
            AutomationProperties.SetHelpText(btn, $"{model.Detail}. {line}");
            ToolTipService.SetToolTip(btn, model.Detail);
            row!.At(btn, 358 * column, 0, 346, 71);
        }
        Hint(SpeechModels.Find(_prefs.Model).Detail);
        if (_catalogFailed)
            Row().At(Btn("Retry model check", () => { _catalogFailed = false; Settings(CaptionPage); }, size: 19), 0, 0, 243, 52);
    }

}
