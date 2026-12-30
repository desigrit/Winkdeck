using HQ;

static class SystemDetailTests
{
    public static void Verify(Action<bool, string> check)
    {
        for (int mask = 0; mask < 1 << Layout.Count; mask++)
        {
            var prefs = new Preferences();
            for (int j = 0; j < Layout.Count; j++) prefs.Tiles[j].Enabled = j is 0 or 5 || (mask & 1 << j) != 0;
            var layout = Layout.Arrange(prefs.Tiles, true);
            foreach (double center in new double[] { 260, 740, 1360 })
            {
                var popup = Layout.SystemPopup(layout, center);
                check(popup.Width >= 345 && popup.Height >= 244 && popup.X >= 18 && popup.X + popup.Width <= 1902 &&
                    popup.Y + popup.Height <= 704 && !popup.Intersects(layout[5]) &&
                    (layout.Count == 2 ? popup.Y >= layout[0].Y + 132 : !popup.Intersects(layout[0])), "preserve caption controls");
            }
        }
        var start = DateTimeOffset.UnixEpoch;
        Metrics Point(double t, double cpu = 1, double gpu = 2, double mem = 4, double down = 8, double up = 2) =>
            new(cpu, gpu, mem, down, up, "A") { At = start.AddSeconds(t) };
        var history = new MeterHistory();
        check(history.Peak(ResourceKind.Cpu, 30) == null && history.Transferred(30) == null, "empty detail");
        var cpu = Point(1, cpu: 98) with { Processor = new([99, 97], 4.8, 126, new("Build", 87)) };
        var gpu = Point(2, gpu: 97) with { Graphics = new(32, 97, 3, 0, 210, 71, .2, new("Render", 90), []) };
        var memory = Point(3, mem: 46);
        var traffic = Point(4, down: 23, up: 21) with { NetworkApp = new("Transfer", 33) };
        foreach (var item in new[] { Point(0), cpu, gpu, memory, traffic, Point(5, down: 40, up: 1), Point(6, down: 1, up: 41) })
            history.Add(item);
        history.Add(Point(7));
        foreach (int seconds in MeterRanges.Seconds)
        {
            check(history.Peak(ResourceKind.Cpu, seconds) == cpu && history.Peak(ResourceKind.Gpu, seconds) == gpu &&
                history.Peak(ResourceKind.Vram, seconds) == memory && history.Peak(ResourceKind.Network, seconds) == traffic,
                "independent original peaks and apps including combined traffic");
        }
        history.Add(Point(32));
        check(history.Peak(ResourceKind.Cpu, 30)!.Cpu == 1 && history.Peak(ResourceKind.Gpu, 30) == gpu,
            "exact rolling boundary");
        history.Add(Point(80, cpu: 70));
        history.Add(Point(80, cpu: 30));
        check(history.Peak(ResourceKind.Cpu, 60)!.Cpu == 30, "replace live peak");
        history.Add(Point(500));
        check(history.Peak(ResourceKind.Cpu, 3600) == cpu && history.Peak(ResourceKind.Gpu, 86400) == gpu &&
            history.Peak(ResourceKind.Cpu, 300)!.Cpu == 1, "averaging must never erase an isolated high");
        history.Add(Point(501) with { Adapter = "B" });
        history.Add(Point(502));
        check(history.Peak(ResourceKind.Cpu, 86400) == cpu && history.Peak(ResourceKind.Vram, 86400)!.Vram == 4 &&
            history.Peak(ResourceKind.Gpu, 86400)!.Gpu == 2, "adapter change resets GPU and VRAM only");
        history.Add(Point(86402));
        check(history.Peak(ResourceKind.Cpu, 86400)!.Cpu == 30, "evict old peaks");
        history.Add(Point(20, cpu: double.NaN));
        check(history.Peak(ResourceKind.Cpu, 86400) == null, "no stale peak after clock rollback");

        history.Clear();
        history.Add(Point(0));
        history.Add(Point(2));
        history.Add(Point(2));
        history.Add(Point(3.5));
        check(history.Transferred(30) == new Traffic(3_500_000, 875_000), "network totals use elapsed time, not sample count");
        history.Add(Point(29));
        history.Add(Point(31));
        check(history.Transferred(30) == new Traffic(4_500_000, 1_125_000) &&
            history.Transferred(60) == new Traffic(5_500_000, 1_375_000), "clip interval and exclude sleep");
        history.Add(Point(32, down: double.NaN));
        history.Add(Point(33, down: 0, up: 0));
        check(history.Transferred(30) == new Traffic(2_500_000, 625_000), "skip missing readings");
        history.Add(Point(86435));
        check(history.Transferred(86400) == null, "discard inactive day");
        history.Clear();
        var rng = new Random(83);
        var points = new List<Metrics>();
        for (int i = 0; i < 90050; i++)
        {
            var point = Point(i, rng.Next(101), rng.Next(101), rng.Next(49), rng.Next(50), rng.Next(40));
            points.Add(point);
            history.Add(point);
        }
        foreach (int seconds in MeterRanges.Seconds)
        {
            var expected = points.TakeLast(seconds + 1).ToArray();
            foreach (var kind in Enum.GetValues<ResourceKind>())
                check(expected.Reverse().MaxBy(p => p.Load(kind)) == history.Peak(kind, seconds), "latest exact peak across day");
            check(history.Transferred(seconds) == new Traffic(expected.Skip(1).Sum(p => p.Down) * 125000,
                expected.Skip(1).Sum(p => p.Up) * 125000), "exact day transfers");
        }
        var engines = new EngineLoads();
        engines.Add("_eng_0_engtype_3D", "Game", 32);
        engines.Add("_eng_0_engtype_3D", "Game", 37);
        engines.Add("_eng_0_engtype_3D", "Player", 8);
        engines.Add("_eng_1_engtype_VideoDecode", "Player", 19);
        engines.Add("_eng_2_engtype_VideoDecode", "Player", 14);
        engines.Add("_eng_5_engtype_VideoEncode", null, 0);
        var data = engines.Details(80, 54, .4, []);
        check(data.ThreeD == 77 && data.Decode == 19 && data.Encode == 0 && double.IsNaN(data.Compute) &&
            engines.Usage == 77 && data.Top == new AppUsage("Game", 69), "merge processes per engine without adding parallel engines");
        engines.Add("_eng_6_engtype_Compute_0", "Compute", 101);
        check(engines.Details(80, 54, .4, []).Compute == 100, "compute alias and scale");
        Dictionary<string, double> apps = new() { ["Player"] = .7, ["Render"] = 4, ["Game"] = 3 };
        check(GpuSample.LargestAllocations(apps, 8).Select(a => a.Name).SequenceEqual(["Render", "Game"]) &&
            GpuSample.LargestAllocations(apps, 6).Length == 0, "rank allocations without inventing an oversized bar");
    }
}
