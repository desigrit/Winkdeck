using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HQ;

public enum ThemeMode { System = 0, Light = 1, Dark = 2 }
public enum MeterStyle { Classic, Tide, Ridgelines, SplitFlap, TuningScale }

public sealed class Preferences
{
    public Tile[] Tiles { get; set; } = Enumerable.Range(0, Layout.Count).Select(i => new Tile { Enabled = i != Layout.Garmin }).ToArray();
    public bool GarminPounds { get; set; } = System.Globalization.RegionInfo.CurrentRegion.IsMetric == false;
    // Read the 1.7.1 split once. Subsequent layouts follow the cards themselves.
    [System.Text.Json.Serialization.JsonPropertyName("TopRows")]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<int, int>? LegacyRows { get; set; }
    public int MeterSeconds { get; set; } = 30;
    public MeterStyle MeterStyle { get; set; } = MeterStyle.Classic;
    public string GitHubRepo { get; set; } = "";
    public GitHubCheckpoint? GitHubCompute { get; set; }
    public string AzureAccount { get; set; } = "";
    public Guid AzureSubscription { get; set; }
    public Guid AzureTenant { get; set; }
    public string? AzureCache { get; set; }
    public bool[] Meters { get; set; } = [true, true, true];
    public int Source { get; set; }
    public Place? Location { get; set; }
    public bool Fahrenheit { get; set; } = true;
    public string Bridge { get; set; } = "";
    public string Certificate { get; set; } = "";
    public string HueKey { get; set; } = "";
    public List<string> Pins { get; set; } = [];
    public string Plug { get; set; } = "";
    public string PlugUser { get; set; } = "admin";
    public string PlugPassword { get; set; } = "";
    public string VlcPassword { get; set; } = "";
    public int VlcPort { get; set; } = 8080;
    public string Display { get; set; } = "";
    // Keep the existing JSON key. Only the startup switch changes this preference.
    public bool FullScreen { get; set; } = true;
    public ThemeMode Theme { get; set; } = ThemeMode.System;
    public int Brightness { get; set; } = 100;
    public bool ModelApproved { get; set; }
    public string Model { get; set; } = "base";
    public HashSet<string> ApprovedModels { get; set; } = [];

    public bool CanUseModel(string id) => ApprovedModels.Contains(id) || (id == "base" && ModelApproved);

    public static string Folder { get; } = ProfileFolder(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    internal static string ProfileFolder(string local)
    {
        // Reuse the old profile in place, including encrypted keys and downloaded models.
        string current = Path.Combine(local, "Winkdeck"), previous = Path.Combine(local, "HQ");
        if (File.Exists(Path.Combine(current, "settings.json"))) return current;
        return File.Exists(Path.Combine(previous, "settings.json")) || Directory.Exists(Path.Combine(previous, "Speech"))
            ? previous : current;
    }
    private static string FileName => Path.Combine(Folder, "settings.json");
    public static Preferences Read()
    {
        try
        {
            var p = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(FileName));
            return Normalize(p, new GarminKeyStore(Folder).Exists);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }
    internal static Preferences Normalize(Preferences? p, bool garminConnected = false)
    {
        if (p?.Tiles is not { Length: 6 or 7 or 8 or Layout.Count } || p.Tiles.Any(t => t is null || t.Size is < 0 or > 2)
            || p.Meters is not { Length: 3 } || !p.Meters.Contains(true) || p.Source is < 0 or > 2
            || p.Bridge is null || p.HueKey is null || p.Plug is null || p.Certificate is null
            || p.Location is { Name: null } or { Timezone: null }
            || p.Pins is null || p.VlcPort is < 1 or > 65535) return new();
        while (p.Tiles.Length < Layout.Count)
        {
            int next = p.Tiles.Length;
            bool ordered = p.Tiles.Select(t => t.Position).Order().SequenceEqual(Enumerable.Range(0, next));
            bool enabled = (next != Layout.Garmin || garminConnected) && p.Tiles.Any(t => t.Enabled);
            p.Tiles = [..p.Tiles, new Tile { Enabled = enabled, Position = ordered ? next : -1 }];
        }
        if (p.LegacyRows != null)
        {
            var visible = Layout.Order(p.Tiles).Where(id => p.Tiles[id].Enabled).ToArray();
            if (visible.Length >= 6 && p.LegacyRows.TryGetValue(visible.Length, out int top) &&
                top is >= 1 and <= Layout.MaxColumns && visible.Length - top is >= 1 and <= Layout.MaxColumns)
                for (int i = 0; i < visible.Length; i++) p.Tiles[visible[i]].Bottom = i >= top;
            p.LegacyRows = null;
        }
        p.AzureAccount ??= "";
        if (p.AzureAccount.Length == 0)
        {
            p.AzureSubscription = p.AzureTenant = Guid.Empty;
            p.AzureCache = null;
        }
        p.GitHubRepo ??= "";
        p.Display ??= "";
        if (p.GitHubRepo.Equals("desigrit/HQ", StringComparison.OrdinalIgnoreCase))
            p.GitHubRepo = "desigrit/Winkdeck";
        if (!MeterRanges.Seconds.Contains(p.MeterSeconds)) p.MeterSeconds = MeterRanges.Seconds[0];
        if (!Enum.IsDefined(p.MeterStyle)) p.MeterStyle = MeterStyle.Classic;
        p.ApprovedModels ??= [];
        if (!Enum.IsDefined(p.Theme)) p.Theme = ThemeMode.System;
        p.Brightness = Math.Clamp(p.Brightness, 10, 100);
        p.Model = SpeechModels.Find(p.Model).Id;
        return p;
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        string tmp = FileName + "." + Guid.NewGuid().ToString("N");
        File.WriteAllText(tmp, JsonSerializer.Serialize(this));
        File.Move(tmp, FileName, true);
    }

    public static string Protect(string text, byte[]? entropy = null) => string.IsNullOrEmpty(text) ? "" :
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(text), entropy, DataProtectionScope.CurrentUser));

    public static string Reveal(string text, byte[]? entropy = null)
    {
        if (string.IsNullOrEmpty(text)) return "";
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(text), entropy, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is CryptographicException or FormatException) { return ""; }
    }
}

public sealed record Place(string Name, double Latitude, double Longitude, string Timezone);
public sealed record Tile
{
    public bool Enabled { get; set; } = true;
    public bool? Bottom { get; set; }
    public int Position { get; set; } = -1;
    public int Size { get; set; } = 1;
    public int W { get; set; }
    public int H { get; set; }
    public int SetW { get; set; }
    public int SetH { get; set; }
    public int OrderW { get; set; }
    public int OrderH { get; set; }
    public int Anchor { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Manual => W > 0 || H > 0;
    public void Preset(int value)
    {
        Size = value;
        W = H = SetW = SetH = OrderW = OrderH = Anchor = 0;
    }
}
