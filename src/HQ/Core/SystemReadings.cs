namespace HQ;

public enum ResourceKind { Cpu, Gpu, Vram, Network }
public sealed record AppUsage(string Name, double Value);
public sealed record CpuDetails(double[] Cores, double GHz, double Watts, AppUsage? Top);
public sealed record GpuDetails(double ThreeD, double Compute, double Decode, double Encode,
    double Watts, double Celsius, double Shared, AppUsage? Top, AppUsage[] Allocations);

public partial record Metrics
{
    public CpuDetails? Processor { get; init; }
    public GpuDetails? Graphics { get; init; }
    public AppUsage? NetworkApp { get; init; }
    public double Load(ResourceKind kind) => kind switch
    {
        ResourceKind.Cpu => Cpu,
        ResourceKind.Gpu => Gpu,
        ResourceKind.Vram => MemoryLoad,
        _ => Down + Up
    };
}

public readonly record struct Traffic(double Received, double Sent)
{
    public static Traffic operator +(Traffic a, Traffic b) => new(a.Received + b.Received, a.Sent + b.Sent);
    public static Traffic operator -(Traffic a, Traffic b) => new(a.Received - b.Received, a.Sent - b.Sent);
    public static Traffic operator *(Traffic a, double scale) => new(a.Received * scale, a.Sent * scale);
}

public sealed partial class MeterHistory
{
    // A decreasing queue per metric retains original samples, including their
    // app and sensor values. A newer equal peak replaces an older one.
    readonly LinkedList<Metrics>[] _peaks = [new(), new(), new(), new()];
    readonly TrafficWindow[] _totals = MeterRanges.Seconds.Select(seconds => new TrafficWindow(seconds)).ToArray();
    DateTimeOffset? _intervalStart;

    void ClearDetails()
    {
        foreach (var queue in _peaks) queue.Clear();
        foreach (var total in _totals) total.Clear();
        _intervalStart = null;
    }

    void AddDetails(Metrics previous, Metrics sample)
    {
        if (previous.Adapter != sample.Adapter || previous.Capacity != sample.Capacity)
        {
            _peaks[(int)ResourceKind.Gpu].Clear();
            _peaks[(int)ResourceKind.Vram].Clear();
        }
        // Like the plots, keep the tip separate until the next timestamp.
        if (sample.At == previous.At) return;
        for (int i = 0; i < _peaks.Length; i++)
        {
            var kind = (ResourceKind)i;
            var queue = _peaks[i];
            while (queue.First is { } head && sample.At - head.Value.At > TimeSpan.FromDays(1))
                queue.RemoveFirst();
            if (kind is ResourceKind.Gpu or ResourceKind.Vram &&
                (previous.Adapter != sample.Adapter || previous.Capacity != sample.Capacity)) continue;
            double value = previous.Load(kind);
            if (!double.IsFinite(value)) continue;
            while (queue.Last is { } tail && tail.Value.Load(kind) <= value) queue.RemoveLast();
            queue.AddLast(previous);
        }
        foreach (var total in _totals) total.Advance(_intervalStart, previous, sample.At);
        _intervalStart = previous.At;
    }

    public Metrics? Peak(ResourceKind kind, int seconds)
    {
        if (Latest is not { } now) return null;
        double value = now.Load(kind);
        foreach (var sample in _peaks[(int)kind])
        {
            if ((now.At - sample.At).TotalSeconds > seconds) continue;
            if (!double.IsFinite(value) || sample.Load(kind) > value) return sample;
            break;
        }
        return double.IsFinite(value) ? now : null;
    }

    public Traffic? Transferred(int seconds)
    {
        int i = Array.IndexOf(MeterRanges.Seconds, seconds);
        return i < 0 || Latest == null ? null : _totals[i].Read(_intervalStart, Latest);
    }

    // Rates describe the preceding interval. Integrate actual elapsed time,
    // clipping the oldest interval at the left edge. Never integrate across sleep.
    sealed class TrafficWindow(int seconds)
    {
        readonly record struct Interval(DateTimeOffset Start, DateTimeOffset End, Traffic Amount);
        readonly Queue<Interval> _data = new();
        Traffic _sum;

        static Interval? Measure(DateTimeOffset? start, Metrics end)
        {
            if (start is not { } at || end.At <= at || end.At - at > Gap ||
                !double.IsFinite(end.Down + end.Up)) return null;
            var bytes = new Traffic(end.Down, end.Up) * ((end.At - at).TotalSeconds * 125_000);
            return new(at, end.At, bytes);
        }

        public void Clear() { _data.Clear(); _sum = default; }
        public void Advance(DateTimeOffset? start, Metrics previous, DateTimeOffset now)
        {
            if (Measure(start, previous) is { } next)
            {
                _data.Enqueue(next);
                _sum += next.Amount;
            }
            while (_data.TryPeek(out var head) && (now - head.End).TotalSeconds >= seconds)
                _sum -= _data.Dequeue().Amount;
            if (_data.Count == 0) _sum = default;
        }
        public Traffic? Read(DateTimeOffset? start, Metrics now)
        {
            var current = Measure(start, now);
            if (_data.Count == 0 && current == null) return null;
            Traffic result = _sum + (current?.Amount ?? default);
            if (_data.TryPeek(out var head))
            {
                double extra = (now.At - head.Start).TotalSeconds - seconds;
                if (extra > 0) result -= head.Amount * (extra / (head.End - head.Start).TotalSeconds);
            }
            return new(Math.Max(0, result.Received), Math.Max(0, result.Sent));
        }
    }
}
