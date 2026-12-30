using System.Diagnostics;
using System.Runtime.InteropServices;

namespace HQ;

// One PDH collection per group. Fixed counters and wildcard counters have
// different readers, and missing providers leave only their own fields empty.
internal sealed unsafe class PerformanceQuery : IDisposable
{
    [DllImport("pdh.dll")] static extern uint PdhOpenQueryW(nint src, nuint tag, out nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounterW(nint query, string name, nuint tag, out nint counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll")] static extern uint PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint bytes, out uint count, nint data);
    [DllImport("pdh.dll")] static extern uint PdhGetFormattedCounterValue(nint counter, uint format, nint type, out Value data);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(nint query);
    [StructLayout(LayoutKind.Sequential)]
    struct Value { public uint Status; public double Number; }
    [StructLayout(LayoutKind.Sequential)]
    struct Entry { public nint Name; public Value Data; }
    const uint DoubleUncapped = 0x200 | 0x8000;
    nint _query;
    byte[] _buffer = [];

    public PerformanceQuery() => PdhOpenQueryW(0, 0, out _query);
    public nint Add(string path) => _query != 0 && PdhAddEnglishCounterW(_query, path, 0, out var handle) == 0 ? handle : 0;
    public bool Collect() => _query != 0 && PdhCollectQueryData(_query) == 0;
    public double Number(nint counter) => counter != 0 && PdhGetFormattedCounterValue(counter, DoubleUncapped, 0, out var v) == 0
        && v.Status <= 1 ? v.Number : double.NaN;

    public void Each(nint counter, Action<string, double> visit)
    {
        if (counter == 0) return;
        uint bytes = 0;
        PdhGetFormattedCounterArrayW(counter, DoubleUncapped, ref bytes, out _, 0);
        if (bytes is 0 or > 33554432) return;
        if (bytes > _buffer.Length) _buffer = new byte[bytes + 2048];
        bytes = (uint)_buffer.Length;
        fixed (byte* data = _buffer)
        {
            if (PdhGetFormattedCounterArrayW(counter, DoubleUncapped, ref bytes, out var count, (nint)data) != 0 ||
                count > _buffer.Length / sizeof(Entry)) return;
            for (int i = 0; i < count; i++)
            {
                Entry item = ((Entry*)data)[i];
                if (item.Data.Status > 1 || !double.IsFinite(item.Data.Number) || item.Data.Number < 0) continue;
                if (Marshal.PtrToStringUni(item.Name) is { } name) visit(name, item.Data.Number);
            }
        }
    }
    public void Dispose()
    {
        if (_query != 0) PdhCloseQuery(_query);
        _query = 0;
    }
}

internal sealed unsafe class CpuCounters : IDisposable
{
    readonly PerformanceQuery _data = new();
    readonly nint _cores, _frequency, _power;
    readonly Dictionary<string, int> _physical = [];

    [DllImport("kernel32.dll")]
    static extern bool GetSystemCpuSetInformation(byte* buffer, uint length, out uint returned, nint process, uint flags);

    public CpuCounters()
    {
        _cores = _data.Add(@"\Processor Information(*)\% Processor Time");
        _frequency = _data.Add(@"\Processor Information(_Total)\Actual Frequency");
        _power = _data.Add(@"\Energy Meter(*)\Power");
        _data.Collect();
        GetSystemCpuSetInformation(null, 0, out uint length, 0, 0);
        if (length is 0 or > 1048576) return;
        fixed (byte* start = new byte[length])
        {
            if (!GetSystemCpuSetInformation(start, length, out uint size, 0, 0)) return;
            // Each SYSTEM_CPU_SET_INFORMATION has a variable-size header followed
            // by a group, logical index and physical core index for CpuSetInformation.
            for (uint i = 0; i + 16 <= size;)
            {
                var p = start + i;
                uint step = *(uint*)p;
                if (step < 16 || step > size - i) break;
                if (*(uint*)(p + 4) == 0)
                {
                    int group = *(ushort*)(p + 12);
                    _physical[$"{group},{p[14]}"] = group * 256 + p[15];
                }
                i += step;
            }
        }
    }
    public CpuDetails? Read(AppUsage? top)
    {
        if (!_data.Collect()) return null;
        double frequency = _data.Number(_frequency) / 1000;
        double milliwatts = 0;
        _data.Each(_power, (name, value) =>
        {
            if (name.StartsWith("RAPL_Package", StringComparison.OrdinalIgnoreCase) &&
                name.EndsWith("_PKG", StringComparison.OrdinalIgnoreCase)) milliwatts += value;
        });
        var groups = new SortedDictionary<int, (double Sum, int Count)>();
        _data.Each(_cores, (name, value) =>
        {
            if (!_physical.TryGetValue(name, out int key))
            {
                int comma = name.IndexOf(',');
                if (comma < 0 || !int.TryParse(name.AsSpan(0, comma), out int group) ||
                    !int.TryParse(name.AsSpan(comma + 1), out int logical)) return;
                key = group * 256 + logical;
            }
            var old = groups.GetValueOrDefault(key);
            groups[key] = (old.Sum + Math.Min(100, value), old.Count + 1);
        });
        return new(groups.Values.Select(g => g.Sum / g.Count).ToArray(), frequency > 0 ? frequency : double.NaN,
            milliwatts is > 0 and < 5_000_000 ? milliwatts / 1000 : double.NaN, top);
    }
    public void Dispose() => _data.Dispose();
}

internal sealed unsafe class AppCounters
{
    [DllImport("kernel32.dll")] static extern nint OpenProcess(uint access, bool inherit, int id);
    [DllImport("kernel32.dll")] static extern bool GetProcessTimes(nint handle, out long created, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);
    [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(nint handle, int type, byte* data, int length, out int written);
    readonly record struct AppSample(string Name, long Created, long Cpu, ulong? Bytes);
    Dictionary<int, AppSample> _previous = [], _current = [];
    readonly Dictionary<string, double> _load = new(StringComparer.OrdinalIgnoreCase), _traffic = new(StringComparer.OrdinalIgnoreCase);
    public AppUsage? Cpu { get; private set; }
    public AppUsage? Network { get; private set; }
    public string? Name(int pid) => _previous.TryGetValue(pid, out var state) ? state.Name : null;

    // PROCESS_ENERGY_VALUES, Win10 2004+ x64. The first eight QWORDs are
    // CPU cycles, followed by disk/tail energy and then NetworkTxRxBytes.
    // Read only the aggregate byte count. No connections or addresses.
    static ulong? NetworkBytes(nint process)
    {
        byte* data = stackalloc byte[512];
        return NtQueryInformationProcess(process, 76, data, 512, out int length) == 0 && length is >= 144 and <= 512
            ? *(ulong*)(data + 88) : null;
    }

    public static AppUsage? Leader(Dictionary<string, double> values)
    {
        if (values.Count == 0) return null;
        var top = values.MaxBy(pair => pair.Value);
        return top.Value > 0 ? new(top.Key, top.Value) : null;
    }

    public void Read(double seconds, double ticks)
    {
        _load.Clear();
        _traffic.Clear();
        _current.Clear();
        foreach (var app in Process.GetProcesses())
        {
            using (app)
            {
                int pid = app.Id;
                if (pid == 0) continue;
                var handle = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
                if (handle == 0) continue;
                try
                {
                    if (!GetProcessTimes(handle, out long start, out _, out long kernel, out long user)) continue;
                    bool same = _previous.TryGetValue(pid, out var old) && old.Created == start;
                    string name = same ? old.Name : app.ProcessName switch
                    {
                        "Code" => "VS Code", "chrome" => "Chrome", "msedge" => "Edge",
                        "steam" => "Steam", "blender" => "Blender", "explorer" => "Explorer",
                        string n => n
                    };
                    var state = new AppSample(name, start, kernel + user, NetworkBytes(handle));
                    _current[pid] = state;
                    if (!same || seconds is <= 0 or >= 5) continue;
                    if (ticks > 0 && state.Cpu > old.Cpu)
                        _load[name] = Math.Min(100, _load.GetValueOrDefault(name) + 100d * (state.Cpu - old.Cpu) / ticks);
                    if (state.Bytes is { } bytes && old.Bytes is { } before && bytes > before)
                        _traffic[name] = _traffic.GetValueOrDefault(name) + (bytes - before) * 8e-6 / seconds;
                }
                catch (InvalidOperationException) { } // Process exited between snapshots.
                finally { CloseHandle(handle); }
            }
        }
        (_previous, _current) = (_current, _previous);
        Cpu = Leader(_load);
        Network = Leader(_traffic);
    }
}
