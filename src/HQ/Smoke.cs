using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace HQ;

internal sealed partial class MainWindow
{
    static bool VerifyThemeRestart => App.Testing && Environment.GetCommandLineArgs().Contains("--theme-restart");
    static bool VerifyBackgroundSpeech => App.Testing && Environment.GetCommandLineArgs().Contains("--background-speech");

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern nint GetForegroundWindow();

    async Task BackgroundSpeech(Func<Canvas, string, Task> press, Func<string, int, Task<byte[]>> capture)
    {
        var other = (nint)long.Parse(Environment.GetEnvironmentVariable("HQ_TEST_FOREGROUND")!);
        if (other == 0 || other == WinRT.Interop.WindowNative.GetWindowHandle(this))
            throw new Exception("Expected a separate foreground window");
        _prefs.Model = "small";
        _prefs.ApprovedModels.Add("small");
        _prefs.Source = 1;
        File.WriteAllText("ready.txt", "Ready for foreground window");
        for (int i = 0; i < 100 && GetForegroundWindow() != other; i++) await Task.Delay(100);
        void CheckFocus()
        {
            if (GetForegroundWindow() != other || !AppWindow.IsVisible)
                throw new Exception("Winkdeck must be visible with the other window in front");
        }
        CheckFocus();
        await press(_panels[0], "Listen");
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var words = new HashSet<string>();
        double maxOffset = 0;
        bool first = false, overflow = false;
        int samples = 0;
        string last = "";
        while (timer.Elapsed.TotalSeconds < 205)
        {
            await Task.Delay(150);
            CheckFocus();
            samples++;
            if (!Listening || _transcript == null) throw new Exception("Speech process stopped");
            var viewer = _transcript.Host.Viewer;
            string text = _transcript.Current.Text;
            if (last != text)
            {
                last = text;
                File.AppendAllText("transcript.txt", $"{timer.Elapsed.TotalSeconds:F1}s  {text}{Environment.NewLine}");
            }
            if (_speech.Buffer.Status != "Listening" || _speech.Buffer.Lines.Count == 0) continue;
            if (text != _speech.Buffer.Lines[^1]) throw new Exception("The live text fell behind recognition");
            words.Add(text);
            if (!first && text.Contains("weather", StringComparison.OrdinalIgnoreCase))
            {
                first = true;
                await capture("first-phrase", 0);
            }
            double top = viewer.VerticalOffset;
            maxOffset = Math.Max(top, maxOffset);
            bool atEnd = viewer.ScrollableHeight > 20 && Math.Abs(top - viewer.ScrollableHeight) < 2;
            if (atEnd && !overflow) { overflow = true; await capture("first-scroll", 0); }
            if (!atEnd || !first || words.Count < 4 || !text.Contains("umbrella", StringComparison.OrdinalIgnoreCase)) continue;
            await capture("last-phrase", 250);
            CheckFocus();
            if (Math.Abs(viewer.VerticalOffset - viewer.ScrollableHeight) >= 2) continue;
            var reader = _transcript;
            await press(_panels[0], "Stop");
            if (Listening || _speech.Buffer.Lines.Count != 0 || reader.Current.Text != "" || reader.History.Children.Count != 0)
                throw new Exception("Stop did not clear background captions");
            File.WriteAllText("background.ok", $"Whisper Small heard weather through umbrella. {words.Count} text changes, " +
                $"{samples} foreground checks, max scroll {maxOffset:F1} px, newest words visible and stop cleared text.");
            return;
        }
        throw new Exception($"Background recognition timed out. Status {_speech.Buffer.Status}, {words.Count} updates, scroll {maxOffset}.");
    }

    async Task ReviewCaptions(Func<Button, Task> invoke, Func<string, int, Task<byte[]>> capture)
    {
        var buffer = _speech.Buffer;
        var reader = _transcript!;
        var viewer = reader.Host.Viewer;
        bool AtEnd() => reader.Scroll.IsFollowing && !reader.Scroll.IsJumping &&
            viewer.ScrollableHeight > 500 && Math.Abs(viewer.ScrollableHeight - viewer.VerticalOffset) < 2;
        async Task Until(Func<bool> condition, string step)
        {
            for (int i = 0; i < 80 && !condition(); i++) await Task.Delay(50);
            if (!condition()) throw new Exception($"{step}: {viewer.VerticalOffset}/{viewer.ScrollableHeight}, following {reader.Scroll.IsFollowing}");
        }
        void Say(int id, string words, string kind = "final")
        {
            if (!buffer.Apply(buffer.Session, kind, id, words)) throw new Exception($"Rejected caption {id}");
            SpeechChanged();
        }
        void CheckText()
        {
            if (viewer.ComputedVerticalScrollBarVisibility != Visibility.Collapsed ||
                viewer.VerticalScrollMode == ScrollMode.Disabled || !viewer.IsTabStop)
                throw new Exception("The transcript must scroll without a visible scrollbar");
            var rendered = reader.History.Children.Cast<TextBlock>().SelectMany(b => b.Text.Split('\n')).Append(reader.Current.Text);
            if (!rendered.SequenceEqual(buffer.Lines)) throw new Exception("Caption history does not match speech");
        }
        Say(3, "By the clock in the main hall.");
        Say(4, "I’ll grab us coffee on the way.");
        Say(5, "Great. I’ll be near the ticket office.");
        for (int i = 6; i <= 96; i++) Say(i, $"Stop number {i} on the route.");
        await Until(AtEnd, "Initial follow");
        CheckText();
        var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(reader.Host);
        var navigation = (Microsoft.UI.Xaml.Automation.Provider.IScrollProvider)peer.GetPattern(
            Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Scroll);
        // Issue a real navigation request before a queued caption update can snap back.
        Say(97, "The train", "partial");
        navigation.SetScrollPercent(-1, 0);
        await Until(() => viewer.VerticalOffset < 2 && reader.Skip.Visibility == Visibility.Visible, "Review first caption");
        Say(97, "The train is almost at the platform. We’ll be there soon.", "partial");
        Say(98, "Can you see the clock?");
        Say(97, "The train is almost at the platform.");
        Say(99, "Interim", "partial");
        Say(99, "", "discard");
        CheckText();
        await capture("caption-history", 370);
        if (viewer.VerticalOffset >= 2 || reader.Scroll.IsFollowing ||
            !((TextBlock)reader.History.Children[0]).Text.StartsWith("The train gets in at six fifteen."))
            throw new Exception("Reading earlier captions was interrupted");
        navigation.SetScrollPercent(-1, 40);
        await Until(() => Math.Abs(viewer.VerticalOffset / viewer.ScrollableHeight - .4) < .01, "Read midway");
        await Task.Delay(200);
        double saved = viewer.VerticalOffset;
        int next = buffer.Start();
        buffer.Apply(next, "status", 0, "Listening");
        CaptionsTile();
        Say(0, "I’m here by the clock.");
        await Task.Delay(200);
        CheckText();
        if (reader != _transcript || Math.Abs(viewer.VerticalOffset - saved) >= 2 || reader.Scroll.IsFollowing)
            throw new Exception("A source switch lost the reader’s position");
        await invoke(reader.Skip);
        Say(1, "I can see you now.");
        await Until(AtEnd, "Skip to current during an update");
        if (reader.Skip.Visibility != Visibility.Collapsed) throw new Exception("Skip still visible");
        navigation.SetScrollPercent(-1, 50);
        await Until(() => viewer.VerticalOffset < viewer.ScrollableHeight * .55 && !reader.Scroll.IsFollowing, "Pause again");
        navigation.SetScrollPercent(-1, 100 * (1 - 36 / viewer.ScrollableHeight));
        await Until(AtEnd, "Resume near bottom");
        Say(2, "We made it!", "partial");
        await Task.Delay(180);
        await Until(AtEnd, "Follow next words");
        CheckText();
        await capture("caption-current", 80);
        navigation.SetScrollPercent(-1, 0);
        await Until(() => viewer.VerticalOffset < 2 && !reader.Scroll.IsFollowing, "Pause before stop");
    }

    // Only entered by the isolated Windows CI job with --smoke. No devices or accounts.
    async Task SmokeTest()
    {
        try
        {
            Task Press(Canvas parent, string name) =>
                InvokeButton(parent.Children.OfType<Button>().First(b => AutomationProperties.GetName(b) == name));
            IEnumerable<Button> Options() => _options!.Children.OfType<Canvas>().SelectMany(c => c.Children.OfType<Button>());
            Task Option(string name) => InvokeButton(Options().Single(b => AutomationProperties.GetName(b) == name));
            async Task InvokeButton(Button button)
            {
                var peer = new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(button);
                var invoke = (Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)peer.GetPattern(
                    Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke);
                invoke.Invoke();
                await Task.Delay(160);
            }

            void CheckHeaders()
            {
                for (int id = 1; id < Layout.Count; id++)
                {
                    if (!_boxes.ContainsKey(id)) continue;
                    if (_compact && id == 5) continue; // The meter strip has no title.
                    var children = _panels[id].Children;
                    if (children[0] is not FrameworkElement icon || children[1] is not Grid slot ||
                        slot.Children[0] is not TextBlock title || title.IsTextTrimmed ||
                        title.FontSize != 22 || title.FontWeight.Weight != 600 || title.CharacterSpacing != -25 ||
                        ((SolidColorBrush)title.Foreground).Color != Brush(Muted).Color ||
                        icon.Width != 22 || icon.Height != 22 || Canvas.GetLeft(icon) != 24 ||
                        Canvas.GetTop(icon) != 22 || Canvas.GetLeft(slot) != 54 ||
                        Canvas.GetTop(slot) != 13 || slot.Height != 40)
                        throw new Exception($"Inconsistent header on {Layout.Titles[id]} at width {_boxes[id].Width}");
                }
            }

            Task<byte[]> Capture(string name, int delay = 720) => CaptureAt(_stage, name, 1920, 720, delay);
            async Task<byte[]> CaptureAt(UIElement target, string name, int width, int height, int delay)
            {
                await Task.Delay(delay);
                var bmp = new RenderTargetBitmap();
                await bmp.RenderAsync(target, width, height);
                var data = await bmp.GetPixelsAsync();
                using var reader = DataReader.FromBuffer(data);
                var bytes = new byte[data.Length]; reader.ReadBytes(bytes);
                if (bmp.PixelWidth != width || bmp.PixelHeight != height || bytes.All(v => v == 0))
                    throw new InvalidDataException($"Invalid capture {name}, got {bmp.PixelWidth} x {bmp.PixelHeight}");
                using var stream = File.Create(name + ".png");
                using var ras = stream.AsRandomAccessStream();
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, ras);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)bmp.PixelWidth, (uint)bmp.PixelHeight, 96, 96, bytes);
                await encoder.FlushAsync();
                return bytes;
            }

            (int Down, int Slash, int Up, int Unit) CheckInline(byte[] pixels, string expectedRates)
            {
                var surface = _panels[5].Children.OfType<CanvasControl>().Single();
                if (!AutomationProperties.GetName(surface).EndsWith(expectedRates, StringComparison.Ordinal))
                    throw new Exception("Expected both accessible Tide readings: " + expectedRates);

                // Find the two arrows in the dark card or caption bar. Both
                // directions must share one line, with download on the left.
                var b = _boxes[5];
                int left = b.X + (_compact ? b.Width - 392 : 0);
                int center = b.Y + (_compact ? b.Height / 2 :
                    b.Height - (int)((Math.Clamp((b.Height - 58) * .29, 55, 91) + 9) / 2));
                int down = 0, up = 0, lastDown = 0, firstUp = 1920;
                for (int y = center - 12; y <= center + 12; y++)
                for (int x = left; x < b.X + b.Width; x++)
                {
                    int i = (y * 1920 + x) * 4;
                    int blue = pixels[i], green = pixels[i + 1], red = pixels[i + 2];
                    if (green - red > 36 && green - blue > 10) { down++; lastDown = Math.Max(x, lastDown); }
                    if (blue - red > 42 && blue - green > 25) { up++; firstUp = Math.Min(x, firstUp); }
                }
                if (down < 20 || up < 20 || firstUp - lastDown < 55 || firstUp - lastDown > 160)
                    throw new Exception($"Tide Inline arrows: {down} down, {up} up, gap {firstUp - lastDown}");

                // On the dark row the last ink before the upload arrow is the
                // slash. The last ink in the row is the shared unit.
                int slash = -1, unit = -1;
                for (int y = center - 10; y <= center + 10; y++)
                for (int x = lastDown + 4; x < b.X + b.Width; x++)
                {
                    if (pixels[(y * 1920 + x) * 4 + 2] < 85) continue;
                    if (x < firstUp - 4) slash = Math.Max(slash, x);
                    if (x > firstUp) unit = Math.Max(unit, x);
                }
                if (slash < firstUp - 26 || unit < firstUp + 92)
                    throw new Exception($"Tide Inline separator or unit missing: {slash}, {firstUp}, {unit}");
                return (lastDown, slash, firstUp, unit);
            }

            async Task CheckResolution()
            {
                void CheckScale(float expected)
                {
                    foreach (var host in new Panel[] { _panels[5], _powerLayers, _gitLayers })
                    {
                        var surface = host.Children.OfType<CanvasControl>().Single();
                        double actual = surface.Dpi / (96 * _root.XamlRoot.RasterizationScale);
                        if (Math.Abs(actual - expected) > .001 || surface.IsHitTestVisible)
                            throw new Exception($"Expected drawing scale {expected}, got {actual}");
                    }
                }
                CheckScale(1);
                _screen.Stretch = Stretch.Uniform;
                _screen.Width = 3440; _screen.Height = 1440;
                await CaptureAt(_stage, "tide-native", 3440, 1290, 420);
                CheckScale(2);
                // Same layout, text and output size. Only the resolution of the
                // drawing surface changes for the comparison with the old view.
                var b = _boxes[5];
                int w = (int)Math.Round(b.Width * 3440d / 1920), h = (int)Math.Round(b.Height * 3440d / 1920);
                await CaptureAt(_frames[5], "system-after", w, h, 0);
                _panels[5].Children.OfType<CanvasControl>().Single().DpiScale = 1;
                await CaptureAt(_frames[5], "system-before", w, h, 320);
                _screen.Height = 900;
                await Task.Delay(240);
                CheckScale(1.25f);
                MetersTile();
                await Task.Delay(240);
                CheckScale(1.25f);
                _screen.Width = 1280; _screen.Height = 480;
                await Task.Delay(240);
                CheckScale(1);
                _screen.Stretch = Stretch.None;
                _screen.Width = _screen.Height = double.NaN;
                await Task.Delay(200);
                CheckScale(1);

                byte[] wide = await File.ReadAllBytesAsync("first-run.png");
                using var pixels = await DecodeArtwork(wide);
                if (pixels.PixelWidth != 1024 || pixels.PixelHeight != 384)
                    throw new Exception($"Unexpected cover size {pixels.PixelWidth} x {pixels.PixelHeight}");
                var cover = new Image();
                await Artwork(cover, wide);
                if (cover.Source is not SoftwareBitmapSource) throw new Exception("Could not display media artwork");
            }
            if (VerifyBackgroundSpeech)
            {
                await BackgroundSpeech(Press, Capture);
                Close();
                return;
            }
            if (VerifyThemeRestart)
            {
                if (!Dark || _prefs.Theme != ThemeMode.Dark || _root.RequestedTheme != ElementTheme.Dark)
                    throw new Exception("Saved theme was not applied at startup");
                if (Layout.Order(Tiles)[0] != 4 || _boxes[4].X != 18 || _boxes[4].Y != 84)
                    throw new Exception("Saved order was not applied at startup");
                if (_prefs.MeterSeconds != 86400 || _prefs.MeterStyle != MeterStyle.Tide || !_prefs.Tiles[6].Enabled)
                    throw new Exception("GitHub, System style or history interval lost");
                if (_boxes.Values.Count(b => b.Y == 84) != 3 || _boxes.Count != 8)
                    throw new Exception("Saved three and five split was lost on restart");
                if (_prefs.Brightness != 48 || Math.Abs(_shadeLayer.Opacity - .52) > .005 || !Motion)
                    throw new Exception("Brightness or animation default lost on restart");
                if (_prefs.FullScreen || AppWindow.Presenter.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen)
                    throw new Exception("Windowed startup preference lost on restart");
                if (_azure.Statement is not { Projects.Length: 3, Invoiced: true } restored ||
                    restored.Daily[0] != 4.99m || restored.Projects[0].Name != "Studio" ||
                    !AzurePaused || _azure.ShouldRead(DateTimeOffset.UtcNow, true))
                    throw new Exception("Azure cache or retry deadline lost on restart");
                await Capture("azure-restart", 200);
                if (!_panels[Layout.Azure].Children.OfType<Button>().Any(b => AutomationProperties.GetName(b) == "Daily project costs"))
                    throw new Exception("Cached Azure chart missing on restart");
                File.WriteAllText("restart.ok", "Theme, brightness, motion, card order, saved Azure chart and retry time restored on startup.");
                Close();
                return;
            }
            if (Title != "Winkdeck" || Path.GetFileName(Environment.ProcessPath) != "Winkdeck.exe" ||
                !File.Exists(Path.Combine(AppContext.BaseDirectory, "Winkdeck.ico")))
                throw new Exception("Winkdeck executable, title or icon missing");
            await Capture("first-run");
            CheckHeaders();
            var demoMonth = new DateOnly(2027, 5, 1);
            var sessionOne = new GarminActivity(1, "Morning ride", new DateTime(2027,5,12,9,15,0), 1840, 1840, 278, 126, 162, null);
            var sessionTwo = sessionOne with { Id = 2, Name = "Evening strength", Start = sessionOne.Start?.AddHours(8) };
            var example = new WorkoutMonth(demoMonth, [new(demoMonth, 1) { Sessions = [sessionOne] },
                new(demoMonth.AddDays(11), 2) { Sessions = [sessionOne, sessionTwo] },
                new(demoMonth.AddDays(12), 1) { Sessions = [sessionTwo] }, new(demoMonth.AddDays(30), 1) { Sessions = [sessionTwo] }]);
            _garminToday = demoMonth.AddDays(30);
            _calendars[demoMonth] = (example, DateTimeOffset.Now);
            _calendars[demoMonth.AddMonths(-1)] = (new(demoMonth.AddMonths(-1), []), DateTimeOffset.Now);
            Tiles[GarminPage].Enabled = true;
            Relayout(false);
            CheckHeaders();
            var garminCard = _panels[GarminPage];
            if (_boxes.Count != 9 || garminCard.Children.OfType<Button>().Count(b => b.Tag is DateOnly) != 31)
                throw new Exception("Six-week calendar or nine-card layout");
            await Capture("garmin-month", 300);
            await Press(garminCard, "Previous month");
            if (Workouts?.Month != demoMonth.AddMonths(-1)) throw new Exception("Previous Garmin month");
            await Press(garminCard, "This month");
            await InvokeButton(garminCard.Children.OfType<Button>().Single(b => b.Tag is DateOnly { Day: 12 }));
            if (_showDay || _sessions.Length != 2) throw new Exception("Multiple workouts");
            _heart = Enumerable.Range(0, 921).Select(i => new Pulse(i*2, i == 790 ? 162 :
                118+(int)(19*Math.Sin(i*.027)+10*Math.Sin(i*.11)+4*Math.Cos(i*.23)))).ToArray();
            _dayStats = new(8325, null, 57, 83, 27, 36.2);
            GarminTile();
            await Capture("garmin-workout", 280);
            await Press(garminCard, "Day");
            if (!_showDay || _heart == null) throw new Exception("Day tab lost the workout");
            await Capture("garmin-day", 240);
            await Press(garminCard, "Workout");
            await Press(garminCard, "Next workout");
            if (_sessionIndex != 1 || _heart != null || _showDay) throw new Exception("Stale heart rate");
            await Press(garminCard, "Back to calendar");
            await InvokeButton(garminCard.Children.OfType<Button>().Single(b => b.Tag is DateOnly { Day: 3 }));
            if (!_showDay || _dayStats != null || _sessions.Length != 0) throw new Exception("Rest day");
            await Press(garminCard, "Back to calendar");
            Tiles[GarminPage].Enabled = false; GarminVisibility(false); Relayout(false);
            await Press(_panels[Layout.Azure], "Connect Azure");
            if (_page != AzurePage || _settings == null) throw new Exception("Azure Settings not reachable");
            await Capture("azure-connect");
            HideSettings();
            Tiles[Layout.Azure].Enabled = false; Relayout(false);
            _outputs = [new("speaker", "Speakers", true), new("head", "Headphones", false)];
            _charges = [new("mouse", "Mouse", 32), new("keyboard", "Keyboard", 75), new("head", "Headphones", 91)];
            var today = DateOnly.FromDateTime(DateTime.Now);
            var rng = new Random(33);
            _builds = new(new("desigrit", ["desigrit/Winkdeck"], Enumerable.Range(0, 365).Select(i =>
                new Contribution(today.AddDays(i - 364), rng.Next(4) == 0 ? 0 : rng.Next(1, 22))).ToArray()),
                [new("desigrit/Winkdeck",1,"Windows","main","in_progress",DateTimeOffset.Now),
                 new("desigrit/Sunno",2,"Release","main","success",DateTimeOffset.Now)], false);
            var utc = DateOnly.FromDateTime(DateTime.UtcNow);
            _allowance = new("desigrit", utc.AddDays(1 - utc.Day), 12, 5.4m);
            Canvas Meter() => _panels[Layout.GitHub].Children.OfType<Canvas>().Single(e => e.Tag as string == "Compute");
            void CheckCalendar()
            {
                var children = _panels[Layout.GitHub].Children;
                var blocks = children.OfType<Border>().Where(b => ToolTipService.GetToolTip(b) != null).ToArray();
                int expectedDays = 11 * 7 + (int)today.DayOfWeek + 1;
                if (blocks.Length != expectedDays || blocks.Select(b => Canvas.GetLeft(b)).Distinct().Count() != 12 ||
                    blocks.Any(b => b.Width != b.Height || b.Width <= 0))
                    throw new Exception("Expected 12 weeks of square GitHub cells through today");
                var total = _builds!.User.Calendar.TakeLast(expectedDays).Sum(d => d.Count);
                var labels = children.OfType<Grid>().SelectMany(g => g.Children.OfType<TextBlock>())
                    .Where(t => !t.IsTextTrimmed).Select(t => t.Text).ToArray();
                if (!labels.Contains("Last 12 weeks") || !labels.Contains($"{total:N0}"))
                    throw new Exception("GitHub summary must match the visible dates");
                var meter = Meter();
                if (meter.Children.Count != 3 || meter.Children[2] is not Ellipse ring ||
                    Math.Abs(Canvas.GetLeft(ring) + ring.Width / 2 - .55 * meter.Width) > .01 ||
                    Canvas.GetLeft(meter) < 138 || Canvas.GetLeft(meter) + meter.Width > _boxes[6].Width-90)
                    throw new Exception("GitHub allowance ring misaligned");
            }
            await Press(_panels[0], "Listen");
            if (!_modelRequest || Listening) throw new Exception("First Listen needs approval");
            await Press(_panels[0], "Cancel");
            _modelInfo = await Speech.Catalog(Lifetime);
            if (!_modelInfo.Select(m => m.Id).Order().SequenceEqual(SpeechModels.All.Select(m => m.Id).Order()) ||
                _modelInfo.Count(m => m.Recommended) != 1 || _modelInfo.Any(m => m.Device is not ("cpu" or "cuda")) ||
                _modelInfo.Single(m => m.Id == "stream-en").Device != "cpu") throw new Exception("Model catalog mismatch");
            _modelInfo = _modelInfo.Select(s => s with { Ready = false }).ToArray();
            if (_panels[0].Children.OfType<Button>().Count() != 4) throw new Exception("Dashboard controls");
            await Press(_bar, "Settings");
            await Press(_settings!, "Live captions");
            if (_page != CaptionPage) throw new Exception("Model picker");
            await Option("Whisper Small, 490 MB");
            if (_prefs.Model != "small") throw new Exception("Remember model selection");
            if (Options().Count() != SpeechModels.All.Length ||
                Options().Any(b => b.TransformToVisual(_stage).TransformPoint(new Point(0, b.Height)).Y > 671))
                throw new Exception("Speech model options must fit without scrolling");
            await Capture("captions");
            HideSettings();
            await Press(_panels[0], "Listen");
            if (!_modelRequest || Listening) throw new Exception("Model download not confirmed");
            await Capture("download");
            await Press(_panels[0], "Cancel");
            _prefs.ApprovedModels.Add("small");
            _prefs.Location = new("Seattle", 47, -122, "America/Los_Angeles");
            _prefs.Plug = "192.168.1.54";
            _forecast = new(62, 2, 65, 52, [new("1 PM", 2, 63, null, 5), new("2 PM", 2, 64, null, 10), new("3 PM", 3, 63, null, 20), new("4 PM", 61, 60, null, 55)],
                [new("Mon", 2, 65, 53, 10), new("Tue", 1, 67, 51, 0), new("Wed", 61, 58, 46, 90), new("Thu", 2, 63, 52, 20)]);
            _home = new([new("groups/1", "Office", true, 59, true, "FFBD61"), new("groups/2", "Lounge", true, 38, true, "AF96FF"), new("lights/3", "Desk lamp", false, 50, true)],
                [new("a", "Reading", "groups/1"), new("b", "Dusk", "groups/2")]);
            _prefs.Pins.AddRange(["groups/1", "groups/2"]);
            _activeScenes["groups/2"] = "Dusk";
            _track = new("Spotify", "Daylight", "Alma Vale", null, true, 123, 236, true, true, true, true);
            _trackUpdated = DateTimeOffset.UtcNow;
            var sampleTime = DateTimeOffset.UtcNow;
            for (int i = 0; i < 62; i++)
                _metrics.Add(new(39 + 12 * Math.Sin(i * .64), 42 + 15 * Math.Sin(i * .41), 7.5 + .65 * Math.Sin(i * .34),
                    28 + 19 * Math.Sin(i * .56), 10 + 4 * Math.Sin(i * .5), "demo")
                { At = sampleTime.AddSeconds(i - 61) });
            _metrics.Add(new(45, 39, 7.5, 23.6, 11, "demo") { At = sampleTime });
            int[] hour = [123,128,113,121,122,142,143,171,173,168,159,254,503,589,567,601,612,584,617,622,602,562,603,640,611,641,667,578,608,602,610,
                230,181,182,173,171,170,174,173,207,201,197,222,211,228,247,265,291,545,562,669,661,753,784,745,702,672,669,665,685,684];
            void SeedPower(double target)
            {
                var captureTime = DateTimeOffset.Now;
                _history = new History();
                for (int i = 0; i <= 1800; i++)
                {
                    int minute = i / 30;
                    double watts = hour[minute] + (hour[Math.Min(60, minute + 1)] - hour[minute]) * (i % 30) / 30d;
                    _history.Add(captureTime.AddSeconds(i * 2 - 3600), watts + (target - watts) * PowerTone.Smooth((i - 1680) / 120d));
                }
            }
            SeedPower(684);
            var daily = new decimal?[] { 4.99m, 5.42m, 8.12m, 5.80m, 4.55m, 6.04m, 3.73m, 4.36m, 6.30m, 5.04m,
                8.07m, 10.18m, 5.73m, 6.18m, 4.02m, 3.93m, 5.47m, 8.10m, 7.47m, 5.64m, 4.82m };
            Array.Resize(ref daily, 31);
            var studio = daily.Select((d,i) => decimal.Round((d ?? 0) * (.28m + .04m * (i % 5)), 2)).ToArray();
            var hosting = daily.Select((d,i) => decimal.Round((d ?? 0) * (.16m + .07m * (i % 3)), 2)).ToArray();
            var shared = daily.Select((d,i) => (d ?? 0) - studio[i] - hosting[i]).ToArray();
            var statement = new AzureStatement(new(2026, 12, 1), new(daily.Sum()!.Value, "USD"), daily, new(185.36m, "USD"), true)
            {
                Projects = [new("Studio", studio), new("Hosting", hosting), new("Shared", shared)]
            };
            void CheckAzure(string footer)
            {
                var panel = _panels[Layout.Azure];
                var labels = panel.Children.OfType<Grid>().SelectMany(g => g.Children.OfType<TextBlock>()).ToArray();
                if (!labels.Any(label => label.Text == footer) || labels.Any(label => label.IsTextTrimmed) ||
                    panel.Children.OfType<Border>().Count() != 32 ||
                    panel.Children.OfType<Border>().Count(b => b.Background is LinearGradientBrush brush &&
                        brush.GradientStops.Count == 6 && brush.GradientStops[0].Offset == 0 && brush.GradientStops[5].Offset == 1) != 21)
                    throw new Exception("Azure amounts or daily chart do not fit");
                CheckHeaders();
            }
            Tiles[Layout.Azure].Enabled = true; _azure = new(statement, DateTimeOffset.UtcNow);
            Relayout(false); await Capture("azure-light");
            CheckAzure("November bill");
            _azureRequest = new();
            AzureTile(); await Capture("azure-refreshing", 280);
            CheckAzure("November bill");
            _azureRequest.Dispose(); _azureRequest = null;
            AzureTile(); await Task.Delay(120);
            var projectChart = _panels[Layout.Azure].Children.OfType<Button>().Single(b => AutomationProperties.GetName(b)=="Daily project costs");
            await InvokeButton(projectChart);
            var breakdown = (Flyout)projectChart.Flyout;
            var dailyRows = (StackPanel)((ScrollViewer)((StackPanel)breakdown.Content).Children[1]).Content;
            if (!breakdown.IsOpen || dailyRows.Children.Count != 4) throw new Exception("Missing project breakdown");
            var navigation = (Grid)((StackPanel)breakdown.Content).Children[0];
            await InvokeButton((Button)navigation.Children[0]);
            if (((TextBlock)((Grid)dailyRows.Children[0]).Children[0]).Text is not ("December 20" or "Dec 20"))
                throw new Exception("Previous Azure day");
            breakdown.Hide();
            await Task.Delay(250);
            Tiles[Layout.Azure].Enabled = false;
            Relayout(false); await Capture("dashboard");
            CheckHeaders();
            if (_brightnessButton?.Content is not AnimatedVisualPlayer sun || sun.Duration <= TimeSpan.Zero ||
                !_panels[5].Children.OfType<AnimatedVisualPlayer>().Any(a => a.Duration > TimeSpan.Zero))
                throw new Exception("Native Lottie assets did not load");
            if (_time == null || !(_time.Text.EndsWith(" AM") || _time.Text.EndsWith(" PM")) ||
                _time.TextAlignment != TextAlignment.Center || _date?.TextAlignment != TextAlignment.Center)
                throw new Exception("Clock and date");
            if (_numbers[2]?.Text != "7.5 G" || _plots[1] != null || _plots[0] == null || _plots[2] == null ||
                _numbers.Any(t => t == null || t.IsTextTrimmed)) throw new Exception("Shared timeline values");
            await Press(_panels[5], "Show 60 seconds of history");
            if (_prefs.MeterSeconds != 60) throw new Exception("Graph range");
            await Capture("minute");
            foreach (int range in new[] { 300, 3600, 86400, 30 })
            {
                await Press(_panels[5], $"Show {MeterRanges.Description(range)} of history");
                if (_prefs.MeterSeconds != range) throw new Exception($"History cycle failed at {range}");
            }
            if (_prefs.MeterSeconds != 30) throw new Exception("Graph range restore");
            await Press(_quickControls!, "Audio output");
            await Capture("audio-output");
            var choices = (StackPanel)_quickPanel!.Children.OfType<ScrollViewer>().Single().Content;
            await InvokeButton(choices.Children.OfType<Button>().Last());
            if (!_outputs[1].Active || _quickPanel != null) throw new Exception("Output switch");
            await Press(_quickControls!, "Peripheral batteries");
            await Capture("battery-levels");
            if (_quickPanel == null || _showAudio || !AutomationProperties.GetItemStatus(_chargeButton!).Contains("32%"))
                throw new Exception("Peripheral charge menu");
            await Press(_quickControls!, "Peripheral batteries");
            await Press(_panels[0], "Listen");
            if (!Listening || !_compact || _speech.Buffer.Lines.Count != 2) throw new Exception("Listen");
            await Capture("listening");
            CheckHeaders();
            var lightRows = _panels[1].Children.OfType<Border>().ToArray();
            if (lightRows.Length != 2 || lightRows.Any(b => b.Width != _boxes[1].Width - 36))
                throw new Exception("Home buttons should fill the narrow card");
            var first = (Canvas)lightRows[0].Child;
            if (first.Children.OfType<Border>().Any(b => b.Height == 3)) throw new Exception("Brightness grip was retained");
            await Press(first, "Toggle Office");
            if (_home.Lights[0].On) throw new Exception("Lamp stayed on");
            await Press(first, "Toggle Office");
            if (!_home.Lights[0].On || !_stage.Children.OfType<AnimatedVisualPlayer>().Any(a => a.Source is MotionArt.SwitchGlow))
                throw new Exception("Lamp animation and toggle");
            await Capture("lamp-motion", 0);
            await ReviewCaptions(InvokeButton, Capture);
            var reader = _transcript!;
            await Press(_panels[0], "Stop");
            if (_speech.Buffer.Lines.Count > 0 || _compact || _transcript != null || reader.History.Children.Count != 0 ||
                reader.Current.Text.Length != 0 || reader.Scroll.IsJumping || reader.Panel.Parent != null)
                throw new Exception("Stop did not clear the full transcript");
            Tiles[6].Enabled = false; Relayout(false);
            await Press(_bar, "Edit layout");
            var balanced = _boxes;
            Layout.Resize(Tiles, 1, true, 360); PreviewResize();
            if (_boxes[4].Height != 244 || new[] { 0, 2, 3, 5 }.Any(i => _boxes[i] != balanced[i]))
                throw new Exception("Height changed an adjacent column");
            Layout.Resize(Tiles, 3, true, 341); PreviewResize();
            Layout.Resize(Tiles, 2, true, 320); PreviewResize();
            if (_boxes.Values.Select(b => b.Height).Distinct().Count() != 6 ||
                _grips.Values.Any(g => g.Wide.Visibility != Visibility.Visible || g.Tall.Visibility != Visibility.Visible))
                throw new Exception("Independent tile handles");
            await Capture("edit");
            await Press(_bar, "Save layout");
            var varied = _boxes;
            await Capture("individual-heights");
            await Press(_bar, "Edit layout");
            await InvokeButton(_grips[2].CardButton);
            if (_picked != 2) throw new Exception("Tap selection");
            await InvokeButton(_grips[3].CardButton);
            if (Layout.Order(Tiles)[2] != 3 || Tiles[3].H != 341) throw new Exception("Tap swap with manual sizes");
            Layout.Resize(Tiles, 1, true, 244); PreviewResize();
            if (_bar.Children.OfType<Button>().Any(b => AutomationProperties.GetName(b) == "Cancel") ||
                CancelOnBackground(new Point(95, 180)) || CancelOnBackground(new Point(1620, 41)) ||
                !CancelOnBackground(new Point(300, 41))) throw new Exception("Tap outside to cancel");
            if (!_boxes.SequenceEqual(varied)) throw new Exception("Cancel changed the saved layout");
            await Press(_bar, "Edit layout");
            Layout.Resize(Tiles, 5, false, 750); PreviewResize();
            await Press(_bar, "Save layout");
            var staggered = _boxes;
            await Press(_bar, "Settings");
            await Press(_settings!, "System");
            await Capture("settings");
            await Press(_tileHeader!, "System medium");
            if (Tiles[5].Manual) throw new Exception("Preset must clear manual size");
            await Press(_tileHeader!, "Restore System manual size");
            if (!_boxes.SequenceEqual(staggered)) throw new Exception("Undo lost manual dimensions");
            _prefs.Tiles[4].Enabled = false; Relayout(); HideSettings(); await Capture("five");
            _prefs.Tiles[4].Enabled = true; Relayout();
            if (_boxes[5].Width != 750 || !_boxes.SequenceEqual(staggered)) throw new Exception("Manual restore");
            await Press(_panels[4], "Show the next four days");
            if (!_days) throw new Exception("Forecast row");
            _palette = "groups/1"; LightsTile(); await Capture("palette");
            await Press(_bar, "Settings");
            for (int i = 0; i < Layout.Count; i++)
            {
                if (i == HomePage) _prefs.HueKey = Preferences.Protect("smoke");
                await Press(_settings!, Layout.Titles[i]);
                if (_page != i || _tileHeader == null || _preview == null)
                    throw new Exception("Missing inspector for " + Layout.Titles[i]);
                if (!_settings!.Children.OfType<Button>().Any(b => AutomationProperties.GetName(b) == "Tiles") ||
                    _settings.Children.OfType<Button>().Any(b => AutomationProperties.GetName(b) is "Devices" or "Connections"))
                    throw new Exception("Unexpected Inspector tabs");
                string? fieldName = i switch
                {
                    HomePage => "Bridge IPv4 address", MediaPage => "Port", Layout.Shelly => "Plug IPv4 address",
                    WeatherPage => "City or postal code", Layout.GitHub => "owner/repository", _ => null
                };
                if (fieldName != null && !_options!.Children.OfType<Canvas>().SelectMany(r => r.Children.OfType<TextBox>())
                    .Any(t => AutomationProperties.GetName(t) == fieldName)) throw new Exception("Missing " + fieldName);
                if (_boxes.TryGetValue(i, out var pos))
                {
                    var card = _frames[i].TransformToVisual(_stage).TransformBounds(new(0, 0, pos.Width, pos.Height));
                    if (card.Left < 1210 || card.Right > 1892 || card.Top < 107 || card.Bottom > 691)
                        throw new Exception("Preview bounds for " + Layout.Titles[i] + ": " + card);
                }
                await Capture($"inspector-{i}", 230);
                if (i == HomePage)
                {
                    if (_palette != null) throw new Exception("Palette obscured Home preview");
                    await Option("Hue Bridge");
                    if (Options().Single(b => AutomationProperties.GetName(b) == "Pair").ActualHeight < 48)
                        throw new Exception("Bridge connection is not reachable");
                    _prefs.HueKey = "";
                }
            }
            await Press(_settings!, "App preferences");
            await Press(_settings!, "Tiles");
            if (_page != GarminPage) throw new Exception("Lost the last inspected tile");
            var garminKey = _options!.Children.OfType<Canvas>().SelectMany(c => c.Children.OfType<PasswordBox>()).Single();
            var connectGarmin = Options().Single(b => AutomationProperties.GetName(b) == "Connect Garmin");
            if (_page != GarminPage || garminKey.PasswordRevealMode != PasswordRevealMode.Hidden ||
                connectGarmin.IsEnabled || garminKey.ActualHeight < 48 || connectGarmin.ActualHeight < 48)
                throw new Exception("Garmin key entry or disabled state");
            garminKey.Password = "test";
            // PasswordBox delivers its change notification on the UI dispatcher.
            for (int retry = 0; !connectGarmin.IsEnabled && retry < 40; retry++) await Task.Delay(25);
            if (!connectGarmin.IsEnabled) throw new Exception("Garmin connect not enabled after input");
            garminKey.Password = "";
            for (int retry = 0; connectGarmin.IsEnabled && retry < 40; retry++) await Task.Delay(25);
            if (connectGarmin.IsEnabled) throw new Exception("Garmin connect still enabled after clearing input");
            await Capture("garmin-connect", 260);
            if (!garminKey.IsLoaded) throw new Exception("Garmin key field replaced during entry");
            _calendars[demoMonth] = (example, DateTimeOffset.Now);
            ShowGarmin();
            await Press(_tileHeader!, "Show Garmin, off");
            await Capture("garmin-dates", 320);
            await Option("Replace key");
            if (_options!.Children.OfType<Canvas>().SelectMany(c => c.Children.OfType<PasswordBox>()).Single().Password != "")
                throw new Exception("Garmin replacement must not prefill a key");
            await Option("Cancel");
            await Press(_tileHeader!, "Show Garmin, on");
            if (!_boxes.SequenceEqual(staggered)) throw new Exception("Garmin changed dashboard geometry");
            await Press(_settings!, "Azure");
            await Press(_settings!, "App preferences");
            var system = _root.ActualTheme;
            async Task Pick(ThemeMode choice, ElementTheme expected)
            {
                await Press((Canvas)_options!.Children[1], $"{choice} theme");
                if (_prefs.Theme != choice || _root.RequestedTheme != WindowTheme(choice) ||
                    _root.ActualTheme != expected || Dark != (expected == ElementTheme.Dark) ||
                    ((SolidColorBrush)_board.Background).Color != Brush(Bg).Color ||
                    !((Canvas)_options.Children[1]).Children.OfType<Button>().Any(b =>
                        AutomationProperties.GetName(b) == $"{choice} theme, selected"))
                    throw new Exception("Theme selection failed for " + choice);
            }
            await Pick(ThemeMode.Light, ElementTheme.Light);
            await Pick(ThemeMode.Dark, ElementTheme.Dark);
            await Pick(ThemeMode.System, system);
            await Pick(ThemeMode.Dark, ElementTheme.Dark);
            if (!_boxes.SequenceEqual(staggered)) throw new Exception("Theme changed tile sizes");
            HideSettings();
            _palette = null; _days = false; _prefs.Tiles[5].Preset(1); Relayout(false);
            await Capture("dark-individual-heights");
            foreach (var tile in _prefs.Tiles) tile.Preset(1);
            Tiles[6].Enabled = true;
            Relayout(false);
            var gold = await Capture("dark");
            CheckHeaders();
            CheckCalendar();
            if (Bg != "000000" || _boxes.Count != 7 || _panels[6].Children.OfType<Button>().Count() != 2)
                throw new Exception("Black dashboard or builds");
            var flow = _branchFlow ?? throw new Exception("Missing GitHub animation");
            var liveBuilds = _builds!;
            int frames = flow.Frames;
            ApplyBuilds(liveBuilds, null);
            var moved = await Capture("branch-motion", 570);
            if (_branchFlow != flow || frames == 0 || flow.Frames <= frames || _gitLayers.Children[0].IsHitTestVisible)
                throw new Exception("Branch animation did not advance continuously behind the controls");
            var box = _boxes[Layout.GitHub];
            int hot = 0, changed = 0;
            for (int y = 0; y < box.Height; y++)
            for (int x = 0; x < box.Width; x++)
            {
                if (x >= 3 && x < box.Width-3 && y >= 3 && y < box.Height-3) continue;
                int offset = ((y + box.Y) * 1920 + box.X + x) * 4;
                if (gold[offset+2] - gold[offset] > 36) hot++;
                if (Math.Abs(gold[offset+2] - moved[offset+2]) > 24) changed++;
            }
            if (hot < 80 || changed < 50) throw new Exception($"Missing moving gold border ({hot} gold, {changed} changed)");
            File.WriteAllText("branch.ok", $"Gold border pixels {hot}, changed pixels {changed}, frames advanced {flow.Frames - frames}.");
            var edge = _powerEdge ?? throw new Exception("No Shelly edge");
            var plugBox = _boxes[Layout.Shelly];
            int travel = 0;
            for (int x = 32; x < plugBox.Width - 32; ++x)
            {
                int offset = ((plugBox.Y + 1) * 1920 + plugBox.X + x) * 4;
                if (Math.Abs(gold[offset+2] - moved[offset+2]) > 12) travel++;
            }
            if (!edge.Moving || travel < 18 || _powerLayers.Children[0].IsHitTestVisible)
                throw new Exception($"Shelly moving edge or hit testing failed ({travel} changed)");
            async Task CheckPower(int watts, string color, double minGreen, double maxGreen)
            {
                var previous = edge.Tone;
                SeedPower(watts);
                UpdatePower();
                if (edge.Tone != previous || _watt?.Text != watts.ToString())
                    throw new Exception("A power update must change the number immediately and ease the edge from its last color");
                var pixels = await Capture("shelly-" + color, 820);
                if (_powerEdge != edge || edge.Tone != PowerTone.At(watts) || _watt?.Text != watts.ToString() ||
                    _powerLive?.Visibility != Visibility.Visible || ((SolidColorBrush)_powerLive.Fill).Color != Brush(Accent).Color)
                    throw new Exception($"Shelly reading, edge or Live dot at {watts} W");
                // Measure the hue of the composited upper edge relative to the charcoal card.
                double red = 0, green = 0;
                for (int x = 40; x < plugBox.Width - 40; x++)
                {
                    int offset = ((plugBox.Y + 1) * 1920 + plugBox.X + x) * 4;
                    green += pixels[offset+1] - 41;
                    red += pixels[offset+2] - 39;
                }
                if (red < 1000 || green/red < minGreen || green/red > maxGreen)
                    throw new Exception($"Expected {color} Shelly edge at {watts} W, red {red}, green {green}");
            }
            await CheckPower(500, "gold", .61, .99);
            await CheckPower(700, "orange", .30, .59);
            await CheckPower(900, "red", .04, .27);
            _inspecting = DateTimeOffset.Now.AddMinutes(-55);
            PowerNumber();
            if (_powerLive!.Visibility == Visibility.Visible || _watt!.Text == "900" || edge.Tone != PowerTone.At(900))
                throw new Exception("Inspecting history changed the live edge");
            _inspecting = null;
            SeedPower(400); UpdatePower();
            await Capture("shelly-idle", 810);
            if (_powerEdge != null || _powerLayers.Children.Count != 1 || edge.Moving)
                throw new Exception("Idle Shelly edge did not stop");
            void BuildStatus(string status) => ApplyBuilds(liveBuilds with
                { Runs = [liveBuilds.Runs[0] with { Status = status }, liveBuilds.Runs[1]] }, null);
            BuildStatus("success");
            await Capture("branch-passed", 300);
            if (_branchFlow?.Finishing != true) throw new Exception("No success transition");
            await Task.Delay(1450);
            if (_branchFlow != null || _gitLayers.Children.Count != 1) throw new Exception("Completed build kept animating");
            BuildStatus("queued");
            if (_branchFlow != null) throw new Exception("Queued run lit up before starting");
            BuildStatus("in_progress");
            await Task.Delay(430);
            BuildStatus("failure");
            await Capture("branch-failed", 320);
            if (_branchFlow?.Finishing != true) throw new Exception("No failure transition");
            Ui.Animations = false; // Exercise the reduced-motion rendering path in isolation.
            SeedPower(1000); UpdatePower();
            if (_powerEdge == null || _powerEdge.Moving || _powerEdge.Tone != PowerTone.At(900))
                throw new Exception("Static high power color");
            BuildStatus("in_progress");
            if (_branchFlow != null) throw new Exception("Branch flow ignored reduced motion");
            await Capture("branch-static", 200);
            if (_watt?.Text != "1000" || _powerInk?.Marker.Color != PowerTone.At(900).Edge)
                throw new Exception("Full red must not cap the reported watts");
            _history.Add(DateTimeOffset.Now, double.NaN);
            _powerMessage = "Offline"; UpdatePower();
            if (_powerEdge != null || _powerLive!.Visibility == Visibility.Visible)
                throw new Exception("Stale Shelly glow while offline");
            _powerMessage = ""; SeedPower(684);
            Ui.Animations = true; GitHubTile();
            UpdatePower();
            await Task.Delay(360);
            ApplyBuilds(null, "Offline");
            if (_branchFlow != null) throw new Exception("Stale offline run still animating");
            ApplyBuilds(liveBuilds, null);
            await Press(_quickControls!, "Peripheral batteries"); await Capture("dark-batteries");
            CloseQuickPanel();
            await Press(_quickControls!, "Audio output"); await Capture("dark-audio");
            CloseQuickPanel();
            await Press(_panels[5], "Show 60 seconds of history");
            await Press(_panels[0], "Listen"); await Capture("seven-listening");
            CheckCalendar();
            if (_boxes[5].X + _boxes[5].Width >= Canvas.GetLeft(_quickControls!)) throw new Exception("Quick controls overlap");
            await Press(_panels[0], "Stop");
            Tiles[Layout.Azure].Enabled = true;
            Relayout(false); await Capture("azure-dark");
            CheckAzure("November bill");
            await Press(_bar, "Settings");
            await Press(_settings!, "System");
            if (_page != SystemPage) throw new Exception("Missing System settings");
            foreach (var seconds in MeterRanges.Seconds)
            {
                await Option(MeterRanges.Label(seconds));
                if (_prefs.MeterSeconds != seconds) throw new Exception("System range");
            }
            await Option("60 s");
            await Option("Network");
            if (_prefs.Meters[2]) throw new Exception("Network toggle");
            await Option("Network");
            await Press(_tileHeader!, "Show System, on");
            if (_boxes.ContainsKey(5)) throw new Exception("System still enabled");
            await Press(_tileHeader!, "Show System, off");
            foreach (var (name, style) in new[] { ("Split flap", MeterStyle.SplitFlap), ("Tuning scale", MeterStyle.TuningScale),
                         ("Ridgelines", MeterStyle.Ridgelines), ("Classic", MeterStyle.Classic), ("Tide", MeterStyle.Tide) })
            {
                await Option(name);
                if (_prefs.MeterStyle != style) throw new Exception("System style " + style);
            }
            var settingsShot = await Capture("system-settings", 520);
            if (_systemFace == null || _board.RenderTransform is not CompositeTransform { ScaleX: > 1 } ||
                _systemPreviews.Count != 1) throw new Exception("Missing active tile or caption bar preview");
            // Both gold features must render on the dark face in Settings.
            int goldPixels = 0;
            for (int y = 17; y < 73; y++)
            for (int x = 26; x < 82; x++)
            {
                int i = 4 * (y * 1920 + x);
                if (settingsShot[i + 2] > 225 && settingsShot[i + 1] > 160 && settingsShot[i] < 100) goldPixels++;
            }
            if (goldPixels < 135) throw new Exception($"Incomplete Winkdeck mark in Settings ({goldPixels})");
            HideSettings();
            if (_systemPreviews.Count != 0) throw new Exception("System preview leaked");
            var normalSample = _metrics.Latest!;
            async Task CheckTideHover()
            {
                // Keep the waves still and drive both the WinUI button and the
                // rendered face. No pixel outside the rounded meter may change.
                var box = _boxes[5];
                var face = _systemFace!;
                _metrics.Add(normalSample with { Cpu = 8, Gpu = 1, Vram = 5.1, Down = .2, Up = .1 });
                UpdateMeters(false);
                Task<byte[]> Shot(string suffix) => CaptureAt(_frames[5], "hover-" + suffix, box.Width, box.Height, 280);
                var idle = await Shot("idle");
                foreach (var kind in Enum.GetValues<ResourceKind>())
                {
                    var name = ResourceName(kind);
                    var button = _panels[5].Children.OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Open " + name);
                    if (!VisualStateManager.GoToState(button, "PointerOver", false)) throw new Exception("Missing hover state");
                    face.Hover(kind, true);
                    var hovered = await Shot(name);
                    var left = Canvas.GetLeft(button);
                    var top = Canvas.GetTop(button) + 8;
                    var right = left + button.Width;
                    var bottom = Canvas.GetTop(button) + button.Height - 9;
                    double radius = Math.Min(23, button.Width * .21);
                    int changed = 0;
                    for (int y = 0; y < box.Height; y++)
                    for (int x = 0; x < box.Width; x++)
                    {
                        int p = 4 * (y * box.Width + x);
                        if (Math.Abs(hovered[p + 1] - idle[p + 1]) < 3) continue;
                        changed++;
                        if (kind == ResourceKind.Network)
                        {
                            if (x < box.Width / 2 || y < Canvas.GetTop(button)) throw new Exception("Network hover leaked");
                            continue;
                        }
                        double dx = x + .5 - Math.Clamp(x + .5, left + radius, right - radius);
                        double dy = y + .5 - Math.Clamp(y + .5, top + radius, bottom - radius);
                        if (dx * dx + dy * dy > (radius + 1.5) * (radius + 1.5))
                            throw new Exception($"{name} hover outside meter at {x}, {y}");
                    }
                    if (changed < (kind == ResourceKind.Network ? 10 : 500)) throw new Exception("Missing hover on " + name);
                    VisualStateManager.GoToState(button, "Normal", false);
                    face.Hover(kind, false);
                }
                if (!idle.SequenceEqual(await Shot("restored"))) throw new Exception("Hover lingered after pointer exit");
                _metrics.Add(normalSample);
                UpdateMeters(false);
            }

            async Task CheckDetailViews()
            {
                var initial = _boxes[5];
                var sample = normalSample with
                {
                    Cpu = 28, Gpu = 39, Vram = 10.3, Down = 42.6, Up = 6.8,
                    Processor = new([19,31,22,14,33,21,96,27,17,24,29,12,36,20,18,29],
                        4.82, 72, new("VS Code", 14)),
                    Graphics = new(23, 39, 9, 4, 126, 58, .3, new("Blender", 34),
                        [new("Blender", 6.4), new("Chrome", 2.1)]),
                    NetworkApp = new("Steam", 36.1)
                };
                var spike = sample with
                {
                    At = sample.At.AddSeconds(-18), Cpu = 82, Gpu = 81, Vram = 14.8, Down = 83.4, Up = 12.6,
                    Processor = new([89,74,82,80,81,78,100,90,73,81,80,83,79,81,82,79], 4.98, 148, new("HandBrake", 73)),
                    Graphics = new(36, 81, 6, 3, 253, 66, .5, new("Blender", 76),
                        [new("Blender", 9.5), new("Chrome", 3.1)]),
                    NetworkApp = new("Steam", 79.2)
                };
                var original = _metrics.Window(60);
                _metrics.Clear();
                foreach (var p in original) _metrics.Add(p.At == spike.At ? spike : p);
                Sample(sample);
                foreach (var kind in Enum.GetValues<ResourceKind>())
                {
                    string name = ResourceName(kind);
                    await Press(_panels[5], "Open " + name);
                    if (_detailHost == null || _peak || _detailKind != kind || _detailPopup != null)
                        throw new Exception("Unexpected detail state for " + name);
                    var now = await CaptureAt(_frames[5], "detail-" + name, initial.Width, initial.Height, 270);
                    if (_detailFace is not { Frames: > 0 } || _detailApp?.IsTextTrimmed != false || _detailAmount?.IsTextTrimmed != false)
                        throw new Exception("Missing or clipped reading on " + name);
                    await Press(_detailHost, "Peak");
                    var peak = await CaptureAt(_frames[5], "detail-" + name + "-peak", initial.Width, initial.Height, 240);
                    if (!_peak || now.SequenceEqual(peak) || _boxes[5] != initial || _metrics.Peak(kind, 60) != spike ||
                        _detailLabel?.Text.EndsWith("18s ago") != true)
                        throw new Exception("Peak failed for " + name);
                    if (kind == ResourceKind.Cpu)
                    {
                        await Press(_detailHost, "Show 5 minutes of history");
                        if (!_peak || _prefs.MeterSeconds != 300 || _detailApp.Text != "HandBrake")
                            throw new Exception("Range lost the selected snapshot");
                        foreach (int seconds in new[] { 3600, 86400, 30, 60 })
                            await Press(_detailHost, $"Show {MeterRanges.Description(seconds)} of history");
                    }
                    await Press(_detailHost, "Now");
                    if (_peak) throw new Exception("Could not resume live readings");
                    await Press(_detailHost, kind == ResourceKind.Cpu ? "Return to System" : "Back to System");
                    if (_detailHost != null || _detailFace != null || _boxes[5] != initial)
                        throw new Exception("Detail view not released");
                }
                _metrics.Clear();
                foreach (var p in original) _metrics.Add(p);
                Sample(normalSample);
            }
            async Task CheckSteadyRates(byte[] initial, string name, double down, double up, string expected)
            {
                var before = CheckInline(initial, "Download 23.6 Mbps, Upload 11.0 Mbps");
                Sample(normalSample with { Down = down, Up = up });
                var after = CheckInline(await Capture(name, 230), expected);
                if (before != after) throw new Exception($"Tide Inline moved in {name}: {before} to {after}");
                Sample(normalSample);
            }
            foreach (var style in Enum.GetValues<MeterStyle>().Skip(1))
            {
                _prefs.MeterStyle = style;
                MetersTile();
                var card = await Capture("system-" + style, 350);
                if (_systemFace is not { Frames: > 0 }) throw new Exception("System view did not draw " + style);
                CheckHeaders();
                if (style == MeterStyle.Tide)
                {
                    await CheckSteadyRates(card, "system-tide-idle", 0, .1, "Download 0.0 Mbps, Upload 0.1 Mbps");
                    await CheckSteadyRates(card, "system-tide-upload", 9.9, 987, "Download 9.9 Mbps, Upload 987 Mbps");
                    await CheckResolution();
                    await CheckTideHover();
                    await CheckDetailViews();
                }
                Sample(new(94, 98, 43.2, 1337, 300, "demo") { At = normalSample.At });
                if (style == MeterStyle.Tide)
                {
                    var high = await Capture("system-tide-high", 840);
                    CheckInline(high, "Download 1.3 Gbps, Upload 0.3 Gbps");
                    var tideBox = _boxes[5];
                    // Check the rendered interior above the CPU label. A 94% fill
                    // must reach the upper 15%, even with the ripple and inset.
                    int x = tideBox.X + 24 + (tideBox.Width - 68) / 6;
                    int y = tideBox.Y + 66 + (int)((tideBox.Height - 75 - (tideBox.Height - 58) * .29) * .15);
                    int pixel = (y * 1920 + x) * 4;
                    if (high[pixel+1] - high[pixel+2] < 14)
                        throw new Exception("High CPU load did not reach the top of Tide");
                }
                if (style == MeterStyle.SplitFlap) await Capture("system-flipping", 110);
                _metrics.Add(normalSample);
            }
            _prefs.MeterStyle = MeterStyle.Classic; MetersTile();
            var originalEight = _prefs.Tiles;
            var originalHome = _home;
            _home = _home with { Lights = [.._home.Lights, new("lights/4", "Studio", true, 77, true)] };
            _prefs.Pins.AddRange(["lights/3", "lights/4"]);
            Relayout(false);
            if (_panels[1].Children.OfType<Border>().Count() != 4 || HomeLayout.Columns(_boxes[1].Width) < 2)
                throw new Exception("New pins did not make room in Home");
            await Capture("responsive-pins", 380);
            _prefs.Pins.RemoveRange(2, 2); _home = originalHome; Relayout(false);
            void MoveCard(int id, Point to)
            {
                var from = _boxes[id];
                _origin = new Point(from.X + from.Width / 2d, from.Y + from.Height / 2d);
                DragCard(id, to);
                DropCard(id, to);
            }
            await Press(_bar, "Edit layout");
            var originalGrid = _boxes;
            _origin = new Point(_boxes[3].X + 130, 220);
            var lowerLeft = new Point(98, 530);
            DragCard(3, lowerLeft);
            if (_boxes.Values.Count(b => b.Y == 84) != 3 || _boxes[3].Y == 84 ||
                _proposed == null || !_prefs.Tiles.SequenceEqual(originalEight)) throw new Exception("Live insertion preview");
            await Capture("drag-between-rows", 380);
            ResetPick();
            if (!_boxes.SequenceEqual(originalGrid)) throw new Exception("Canceled drag left cards displaced");
            MoveCard(3, lowerLeft);
            await Capture("rows-edit", 410);
            if (_boxes.Values.Count(b => b.Y == 84) != 3 || _boxes.Values.Count(b => b.Width == 364) != 5)
                throw new Exception("Wrong card count for 3 + 5");
            await Press(_bar, "Save layout");
            await Capture("rows-three-five");
            CheckAzure("Nov bill");
            var threeFive = _boxes;
            await Press(_bar, "Edit layout");
            MoveCard(3, new Point(1850, 220));
            MoveCard(4, new Point(1850, 220));
            if (_boxes.Values.Count(b => b.Y == 84) != 5 || !CancelOnBackground(new Point(10, 100)) ||
                !_boxes.SequenceEqual(threeFive)) throw new Exception("Cancel did not restore row choice");
            await Press(_panels[0], "Listen"); await Capture("azure-listening");
            CheckAzure("Nov bill");
            await Press(_panels[0], "Stop");
            if (!_boxes.SequenceEqual(threeFive)) throw new Exception("Listening changed the row split");
            _prefs.Tiles = originalEight; Relayout(false);
            Layout.Resize(Tiles, Layout.Azure, false, 345);
            Layout.Resize(Tiles, Layout.Azure, true, Layout.MinHeight);
            _azure = new(statement with { Current = new(124837.92m, "CAD"), Previous = new(158673.09m, "CAD"), Invoiced = false },
                DateTimeOffset.UtcNow.AddHours(-4));
            Relayout(false); await Capture("azure-compact");
            CheckAzure("Nov cost");
            _prefs.AzureAccount = "test";
            var directory = new AzureDirectory(Guid.NewGuid(), "Default Directory");
            SetDirectories(new([new(Guid.NewGuid(), "Studio"), new(Guid.NewGuid(), "Visual Studio Enterprise", Directory: directory)],
                [], false));
            _prefs.AzureSubscription = _subscriptions[0].Id;
            var beforeThrottle = _azure;
            _azure = _azure.Pause(new(System.Net.HttpStatusCode.TooManyRequests, TimeSpan.FromMinutes(10)), DateTimeOffset.UtcNow);
            _azure.Store(_prefs);
            AzureTile(); await Capture("azure-throttled", 240);
            CheckAzure("Nov cost");
            await InvokeButton(_panels[Layout.Azure].Children.OfType<Button>().Single(b => AutomationProperties.GetName(b).EndsWith("Azure settings")));
            if (_page != AzurePage || _settings == null) throw new Exception("Open Azure from the bill");
            if (_options!.Children.OfType<Canvas>().SelectMany(c => c.Children.OfType<Button>())
                .Single(b => AutomationProperties.GetName(b) == "Refresh").IsEnabled)
                throw new Exception("Manual refresh allowed during Azure cooldown");
            await Capture("azure-backoff-settings", 200);
            _azure = beforeThrottle; ShowAzure();
            await Capture("azure-settings");
            await Option("Use directory ID");
            if (Options().Single(b => AutomationProperties.GetName(b) == "Use directory").ActualHeight < 48)
                throw new Exception("Azure directory input not revealed");
            await Option("Visual Studio Enterprise");
            if (_prefs.AzureTenant != directory.Id || _prefs.AzureSubscription != _subscriptions[1].Id ||
                _azure.Statement != null || _prefs.AzureCache != null)
                throw new Exception("Subscription didn’t retain its Azure directory");
            SetDirectories(new([], [directory], false));
            ShowAzure();
            await Capture("azure-directory");
            if (!_options!.Children.OfType<Canvas>().SelectMany(c => c.Children.OfType<Button>())
                .Any(b => AutomationProperties.GetName(b) == "Sign in to Default Directory"))
                throw new Exception("Missing Azure directory sign-in");
            await Press(_options!.Children.OfType<Canvas>().First(), "Disconnect");
            if (_azure.Statement != null || _prefs.AzureCache != null || _prefs.AzureSubscription != Guid.Empty ||
                _prefs.AzureAccount != "" || _prefs.AzureTenant != Guid.Empty)
                throw new Exception("Azure disconnect kept billing information");
            HideSettings();
            Tiles[Layout.Azure].Preset(1);
            Tiles[Layout.Azure].Enabled = false;
            Layout.Resize(Tiles, 6, false, 345);
            Layout.Resize(Tiles, 6, true, Layout.MinHeight);
            Relayout(false); await Capture("compact-github");
            CheckCalendar();
            _allowance = _allowance with { Measured = 0 }; GitHubTile();
            await Capture("github-full", 520);
            if (Math.Abs(Canvas.GetLeft(Meter().Children[2]) + 5.5 - Meter().Width) > .1) throw new Exception("Full allowance");
            _allowance = _allowance with { Measured = 10.8m }; GitHubTile();
            await Capture("github-low", 520);
            var tip = (Ellipse)Meter().Children[2];
            if (((SolidColorBrush)tip.Stroke).Color.R < 210) throw new Exception("Low allowance should be warm");
            _allowance = _allowance with { Measured = 12 }; GitHubTile();
            await Capture("github-empty", 520);
            if (((Ellipse)Meter().Children[2]).Opacity > .01) throw new Exception("Empty allowance dot");
            _allowance = _allowance with { Measured = 5.4m }; GitHubTile();
            if (_panels[6].Children.OfType<Button>().Count() != 1 || _boxes[6].Height != Layout.MinHeight)
                throw new Exception("Compact GitHub layout");
            Tiles[6].Preset(1);
            Tiles[6].Enabled = false;
            // Exercise the former size breakpoint and the minimum width side by side.
            Layout.Resize(Tiles, 1, false, 447);
            Layout.Resize(Tiles, 2, false, 448);
            Layout.Resize(Tiles, 5, false, 345);
            Relayout(false);
            await Capture("mixed-headers");
            if (_branchFlow != null) throw new Exception("Hidden GitHub card still animating");
            CheckHeaders();
            if (_plots[2]!.Width < 300) throw new Exception("Narrow network graph should use the whole row");
            if (_numbers.Any(t => t == null || t.IsTextTrimmed)) throw new Exception("Clipped narrow readings");
            var enabledMeters = _prefs.Meters;
            for (int mask = 1; mask < 8; mask++)
            {
                _prefs.Meters = [(mask & 1) != 0, (mask & 2) != 0, (mask & 4) != 0];
                MetersTile();
                if ((_plots[0] != null) != ((mask & 3) != 0) || (_plots[2] != null) != _prefs.Meters[2] ||
                    _plots.OfType<Canvas>().Any(p => p.Height <= 0 || p.Width <= 0))
                    throw new Exception("Meter visibility and layout");
            }
            _prefs.Meters = enabledMeters;
            foreach (var style in Enum.GetValues<MeterStyle>().Skip(1))
            {
                _prefs.MeterStyle = style;
                MetersTile();
                if (style == MeterStyle.Tide)
                {
                    Sample(normalSample with { Down = 0, Up = .1 });
                    var idle = CheckInline(await Capture("system-narrow-Tide", 230), "Download 0.0 Mbps, Upload 0.1 Mbps");
                    _prefs.Meters = [false, false, true];
                    Sample(normalSample with { Down = 99.9, Up = 98.7 });
                    MetersTile();
                    var busy = CheckInline(await Capture("system-network-only", 230), "Download 99.9 Mbps, Upload 98.7 Mbps");
                    if (idle != busy) throw new Exception($"Narrow Tide Inline moved: {idle} to {busy}");
                    _prefs.Meters = enabledMeters;
                    _metrics.Add(normalSample);
                    MetersTile();
                    await Press(_panels[5], "Open CPU");
                    Sample(normalSample with { Processor = new(Enumerable.Range(0,24).Select(i => (i * 31.0) % 100).ToArray(),
                        4.38, 123, new("Long application name for layout testing", 23)) });
                    await CaptureAt(_frames[5], "detail-narrow", _boxes[5].Width, _boxes[5].Height, 370);
                    if (!_detailApp!.IsTextTrimmed || _detailAmount!.IsTextTrimmed ||
                        _detailAmount.TransformToVisual(_detailHost).TransformPoint(new(_detailAmount.ActualWidth, 0)).X >=
                        Canvas.GetLeft(_snapshotButtons[0]))
                        throw new Exception("A long app name must leave the rate and snapshot switch clear");
                    await Press(_detailHost!, "Back to System");
                    Sample(normalSample);
                }
                else await Capture("system-narrow-" + style, 230);
                CheckHeaders();
            }
            _prefs.MeterStyle = MeterStyle.Classic;
            foreach (var tile in Tiles) tile.Preset(1);
            Relayout(false);
            await Press(_bar, "Dim Winkdeck");
            _brightnessSlider!.Value = 48;
            if (!_dimming || _prefs.Brightness != 48 || Math.Abs(_shadeLayer.Opacity - .52) > .005 ||
                _shadeLayer.IsHitTestVisible) throw new Exception("Winkdeck dimmer");
            await Capture("dimmed");
            _brightnessSlider.Value = 100;
            await Press(_bar, "Dim Winkdeck");
            if (_dimming || _shadeLayer.Opacity != 0) throw new Exception("Dimmer restore");
            Layout.Resize(Tiles, 4, false, 345); Layout.Resize(Tiles, 4, true, Layout.MinHeight);
            _days = true; Relayout(false);
            if (_boxes[4].Width != 345 || _boxes[4].Height != 244) throw new Exception("Compact forecast");
            var compactPixels = await Capture("compact-days");
            CheckHeaders();
            var strip = (Canvas)_panels[4].Children.OfType<Button>().Single().Content;
            var values = strip.Children.OfType<Grid>().SelectMany(g => g.Children.OfType<TextBlock>())
                .Where(t => t.Text.Contains('°')).ToArray();
            if (values.Length != 4) throw new Exception("Compact forecast columns");
            for (int i = 0; i < values.Length; i++)
            {
                var text = values[i];
                // TextBlock.ActualWidth is the ink width even when alignment
                // draws the glyphs in the center of a wider column. Measure
                // the displayed numbers in the captured BGRA pixels instead.
                var slot = (Grid)text.Parent;
                var origin = slot.TransformToVisual(_stage).TransformPoint(new(0, 0));
                double axis = strip.TransformToVisual(_stage).TransformPoint(new((i + .5) * strip.Width / 4, 0)).X;
                int min = 1920, max = -1;
                for (int y = (int)Math.Ceiling(origin.Y + 2); y < origin.Y + slot.Height - 1; y++)
                for (int x = (int)Math.Ceiling(origin.X); x < origin.X + slot.Width; x++)
                {
                    int pixel = 4 * (1920 * y + x);
                    if (compactPixels[pixel] < 195 || compactPixels[pixel + 1] < 195 || compactPixels[pixel + 2] < 195) continue;
                    min = Math.Min(min, x);
                    max = Math.Max(max, x);
                }
                if (text.IsTextTrimmed || max <= min || Math.Abs((min + max + 1) / 2d - axis) > 2)
                    throw new Exception($"Day {i} temperature spans {min} to {max}, expected center {axis}");
            }
            await Press(_panels[4], "Show the next four hours");
            if (_days) throw new Exception("Return to hourly forecast");
            Tiles[4].Preset(1); Relayout(false);
            await Press(_bar, "Edit layout");
            var home = _boxes[4];
            if (_powerEdge != null) throw new Exception("Shelly animation remained active in layout editor");
            // Verify the actual WinUI content surface and both resize handles cover their intended targets.
            _board.UpdateLayout();
            foreach (var (id, editor) in _grips)
            {
                var surface = (Grid)editor.CardButton.Content;
                if (surface.ActualWidth < _boxes[id].Width - 12 || surface.ActualHeight < _boxes[id].Height - 12 ||
                    editor.Wide.ActualWidth < 54 || editor.Tall.ActualHeight < 54)
                    throw new Exception("Incomplete touch targets on " + Layout.Titles[id]);
            }
            _origin = new Point(home.X + 250, home.Y + 150);
            DropCard(4, new Point(640, 55));
            if (_picked >= 0 || _floating != null || !_boxes.SequenceEqual(balanced)) throw new Exception("Drop outside cards");
            var dest = new Point(_boxes[0].X + 95, _boxes[0].Y + 132);
            DragCard(4, dest);
            if (_picked != 4 || _boxes[4].X != 18 || _floating == null) throw new Exception("Drag preview");
            await Capture("edit-dark");
            DropCard(4, dest);
            if (_picked >= 0 || _proposed != null || _floating != null || _boxes[4].Y != 84) throw new Exception("Insert at start");
            // Let the next card flow down and verify the original six-card proportions.
            MoveCard(0, new Point(950, 570));
            if (_boxes[4] != balanced[0]) throw new Exception("Reflow after a second move");
            await Press(_bar, "Save layout");
            await Capture("reordered");
            await Press(_bar, "Settings");
            await Press(_settings!, "Now playing");
            var field = _options!.Children.OfType<Canvas>().SelectMany(r => r.Children.OfType<TextBox>())
                .Single(t => AutomationProperties.GetName(t) == "Port");
            field.Text = "65536";
            await Press(_settings!, "Home");
            if (_page != MediaPage || _settings == null) throw new Exception("Unsaved VLC edits on tile switch");
            await Press(_settings, "Discard");
            if (_page != HomePage || _prefs.VlcPort != 8080) throw new Exception("Discard VLC edits");
            await Press(_settings!, "Shelly plug");
            var ip = _options!.Children.OfType<Canvas>().SelectMany(r => r.Children.OfType<TextBox>())
                .Single(t => AutomationProperties.GetName(t) == "Plug IPv4 address");
            ip.Text = "192.168.1.11";
            await Press(_settings!, "Done");
            if (_page != Layout.Shelly || _settings == null) throw new Exception("Unsaved plug settings");
            await Press(_settings, "Discard");
            if (_settings != null || _prefs.Plug == ip.Text) throw new Exception("Discard plug edits");
            await Press(_bar, "Settings");
            await Press(_settings!, "App preferences");
            await Capture("theme-dark");
            if (!Motion || Options().Any(b => AutomationProperties.GetName(b).StartsWith("Animations")))
                throw new Exception("Animation preference still present");
            var modeBefore = AppWindow.Presenter.Kind;
            if (!_prefs.FullScreen) await Option(StartFullLabel + ", off");
            await Option(StartFullLabel + ", on");
            if (_prefs.FullScreen || AppWindow.Presenter.Kind != modeBefore)
                throw new Exception("Startup switch changed current presenter");
            var preferred = _prefs.Display;
            ToggleFull(); await Task.Delay(300);
            if (AppWindow.Presenter.Kind == modeBefore || _prefs.FullScreen || _prefs.Display != preferred)
                throw new Exception("F11 changed startup settings");
            ToggleFull(); await Task.Delay(300);
            AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(1920, 720));
            if (AppWindow.Presenter.Kind != modeBefore || _prefs.FullScreen)
                throw new Exception("F11 did not restore previous mode");
            Ui.Animations = false;
            _prefs.MeterStyle = MeterStyle.Tide;
            MetersTile();
            Sample(normalSample with { Cpu = 96 });
            if (_systemFace is not { Moving: false }) throw new Exception("Unexpected motion in Tide");
            await Press(_panels[5], "Open GPU");
            await Press(_detailHost!, "Peak");
            if (_detailFace is not { Moving: false }) throw new Exception("Unexpected motion in GPU detail");
            await Press(_detailHost!, "Back to System");
            Sample(normalSample);
            Ui.Animations = true;
            await Pick(ThemeMode.Light, ElementTheme.Light);
            await Capture("theme-light");
            await Pick(ThemeMode.Dark, ElementTheme.Dark);
            _prefs.MeterStyle = MeterStyle.Classic;
            MetersTile();
            _prefs.Save();
            HideSettings();
            await Press(_panels[0], "Listen");
            await Capture("dark-listening");
            CheckHeaders();
            var fullStrip = _boxes[5];
            await Press(_panels[5], "Open Network");
            if (_detailPopup == null || !Listening || _boxes[5] != fullStrip) throw new Exception("Strip detail interrupted captions");
            if (Canvas.GetLeft(_detailPopup) < _boxes[0].X + _boxes[0].Width)
                throw new Exception("Strip detail covered caption controls");
            await Capture("detail-strip", 280);
            await Press(_detailHost!, "Back to System");
            if (_detailPopup != null || !Listening) throw new Exception("Strip detail did not close");
            await Press(_bar, "Dim Winkdeck");
            if (_boxes[5].X + _boxes[5].Width >= Canvas.GetLeft(_brightnessButton!) ||
                _plots.Any(plot => plot == null || plot.Width < 125)) throw new Exception("Meters overlap dimmer");
            await Capture("live-dimmer");
            foreach (var style in Enum.GetValues<MeterStyle>().Skip(1))
            {
                _prefs.MeterStyle = style;
                MetersTile();
                var stripShot = await Capture("system-strip-" + style, 300);
                if (style == MeterStyle.Tide)
                    await CheckSteadyRates(stripShot, "system-strip-rounded", 99.99, 999.9, "Download 100.0 Mbps, Upload 1000 Mbps");
                if (_systemFace is not { Frames: > 0 }) throw new Exception("Compact System did not draw " + style);
            }
            _prefs.MeterStyle = MeterStyle.Classic; MetersTile();
            _brightnessSlider!.Value = 10;
            if (Math.Abs(_shadeLayer.Opacity - .90) > .005) throw new Exception("Minimum Winkdeck brightness");
            _brightnessSlider.Value = 100;
            await Press(_bar, "Dim Winkdeck");
            if (_boxes[5] != fullStrip) throw new Exception("Meter strip did not expand");
            _speech.Buffer.Apply(_speech.Buffer.Session, "status", 0, "Audio unavailable. Check the source.");
            SpeechChanged();
            if (_captionStatus?.Text == "Listening" || _transcript?.Current.Text != "Perfect. Where should I meet you?")
                throw new Exception("Audio failure obscures the latest words");
            CardNotice(1, "Check the Hue Bridge and retry.");
            LightsTile();
            if (_cardNotices[1].Parent != _board || Canvas.GetLeft(_cardNotices[1]) < _boxes[0].X + _boxes[0].Width)
                throw new Exception("Device feedback moved over the transcript or vanished during a refresh");
            await Capture("audio-recovery");
            Notice("Check Windows audio devices and permissions.");
            if (Canvas.GetTop(_toast) + _toast.Height >= _boxes[0].Y) throw new Exception("Notice overlaps the transcript");
            _toast.Show(false);
            _speech.Buffer.Apply(_speech.Buffer.Session, "status", 0, "Listening"); SpeechChanged();
            await Press(_bar, "Settings");
            await Press(_settings!, "Live captions");
            await Capture("live-settings");
            await Press(_settings!, "Stop captions");
            if (Listening || _speech.Buffer.Lines.Count > 0 || _boxes[4] != balanced[0]) throw new Exception("Stop from preview");
            HideSettings();
            _prefs.Pins.RemoveRange(1, _prefs.Pins.Count - 1); LightsTile();
            var lamp = _panels[1].Children.OfType<Border>().Single();
            if (lamp.Width > 286 || lamp.Height > 109) throw new Exception("Single favorite grew beyond its maximum size");
            await Capture("one-light");
            Tiles[6].Enabled = Tiles[Layout.Azure].Enabled = true; Relayout(false);
            await Press(_bar, "Edit layout");
            if (_boxes.Values.Count(b => b.Y == 84) == 4)
                MoveCard(_boxes.Where(p => p.Value.Y == 84).MaxBy(p => p.Value.X).Key, new Point(90, 510));
            if (_boxes.Values.Count(b => b.Y == 84) != 3) throw new Exception("Unable to restore three top cards");
            await Press(_bar, "Save layout");
            _prefs.MeterSeconds = 86400;
            _prefs.MeterStyle = MeterStyle.Tide;
            MetersTile();
            await Press(_bar, "Dim Winkdeck");
            _brightnessSlider!.Value = 48;
            await Press(_bar, "Dim Winkdeck");
            _prefs.AzureAccount = Preferences.Protect("smoke");
            _prefs.AzureSubscription = Guid.NewGuid();
            _prefs.AzureTenant = Guid.NewGuid();
            _azure = new(statement, DateTimeOffset.UtcNow.AddHours(-4), DateTimeOffset.UtcNow.AddMinutes(10), 1);
            _azure.Store(_prefs);
            _prefs.Save();
            for (int i = 0; i < 4; i++)
            {
                Sample(new(31, 56, 40, 19, 5, "demo"));
                await Task.Delay(250);
            }
            await _media.Read(Lifetime);
            var trayAvailable = _tray.Registered;
            if (trayAvailable)
            {
                if (AppWindow.IsShownInSwitchers) throw new Exception("Taskbar icon visible");
                int registrations = _tray.Registrations;
                _tray.TestRestart();
                await Task.Delay(450);
                if (!_tray.Registered || _tray.Registrations <= registrations || AppWindow.IsShownInSwitchers)
                    throw new Exception("Tray recovery");
            }
            AppWindow.Hide();
            _tray.TestMenu(0);
            await Task.Delay(300);
            if (!AppWindow.IsVisible) throw new Exception("Show Winkdeck");
            _tray.TestMenu(1);
            await Task.Delay(350);
            if (_settings == null) throw new Exception("Tray settings");
            Closed += (_, _) =>
            {
                if (!_tray.Registered) File.WriteAllText("smoke.ok", "Dimmer, clock, Lottie, headers, Home, timeline, audio, batteries, GitHub, Shelly, Azure, reorder, resize, Settings, themes, tray menu and exit passed. Explorer recovery: " + trayAvailable);
            };
            _tray.TestMenu(3);
        }
        catch (Exception ex) { File.WriteAllText("crash.txt", ex.ToString()); Environment.Exit(1); }
    }
}
