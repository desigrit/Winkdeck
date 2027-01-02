using System.Buffers.Binary;
using System.IO.Compression;

namespace HQ;

// Minimal reader for timestamp and heart_rate in FIT record messages.
// https://developer.garmin.com/fit/protocol/  No file is ever extracted to disk.
internal static class FitPulse
{
    const int MaxBytes = 32 * 1024 * 1024;
    sealed record Definition(int Size, bool BigEndian, int Time, int Heart);

    public static Pulse[] Decode(byte[] data, uint? start, CancellationToken ct)
    {
        if (data.Length > MaxBytes) throw new InvalidDataException();
        if (!data.AsSpan().StartsWith("PK"u8)) return Read(data, start, ct);
        using var archive = new ZipArchive(new MemoryStream(data, false), ZipArchiveMode.Read);
        var file = archive.Entries.FirstOrDefault(x => x.Name.EndsWith(".fit", StringComparison.OrdinalIgnoreCase));
        if (file == null || file.Length is < 14 or > MaxBytes) throw new InvalidDataException();
        using var stream = file.Open();
        byte[] fit = new byte[(int)file.Length];
        stream.ReadExactly(fit);
        return Read(fit, start, ct);
    }

    static Pulse[] Read(ReadOnlySpan<byte> bytes, uint? start, CancellationToken ct)
    {
        if (bytes.Length < 14 || bytes[0] is not (12 or 14) || !bytes.Slice(8, 4).SequenceEqual(".FIT"u8))
            throw new InvalidDataException();
        int p = bytes[0];
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]);
        if (length > bytes.Length - p - 2) throw new InvalidDataException();
        int end = p + (int)length;
        ushort crc = 0;
        foreach (byte b in bytes[..(end + 2)])
        {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++)
                crc = (ushort)((crc >> 1) ^ ((crc & 1) != 0 ? 0xa001 : 0));
        }
        if (crc != 0) throw new InvalidDataException();
        var definitions = new Definition?[16];
        var points = new List<Pulse>();
        uint? stamp = null;
        while (p < end)
        {
            ct.ThrowIfCancellationRequested();
            byte header = bytes[p++];
            bool shortTime = (header & 128) != 0;
            int slot = shortTime ? (header >> 5) & 3 : header & 15;
            if (!shortTime && (header & 64) != 0)
            {
                if (p + 5 > end) throw new InvalidDataException();
                bool big = bytes[p + 1] != 0;
                int global = big ? BinaryPrimitives.ReadUInt16BigEndian(bytes[(p+2)..]) :
                    BinaryPrimitives.ReadUInt16LittleEndian(bytes[(p+2)..]);
                int fields = bytes[p + 4], size = 0, time = -1, heart = -1;
                p += 5;
                for (int i = 0; i < fields; i++, p += 3)
                {
                    if (p + 3 > end) throw new InvalidDataException();
                    if (bytes[p] == 253 && bytes[p + 1] == 4) time = size;
                    if (global == 20 && bytes[p] == 3 && bytes[p + 1] == 1) heart = size;
                    size += bytes[p + 1];
                }
                if ((header & 32) != 0)
                {
                    if (p >= end) throw new InvalidDataException();
                    int extra = bytes[p++];
                    for (int i = 0; i < extra; i++, p += 3)
                    {
                        if (p + 3 > end) throw new InvalidDataException();
                        size += bytes[p + 1];
                    }
                }
                definitions[slot] = new(size, big, time, heart);
                continue;
            }
            var def = definitions[slot] ?? throw new InvalidDataException();
            int omitted = shortTime && def.Time == 0 ? 4 : 0;
            if (p + def.Size - omitted > end) throw new InvalidDataException();
            if (shortTime && stamp is uint previous)
                stamp = previous + (((uint)header - previous) & 31);
            else if (!shortTime && def.Time >= 0)
                stamp = def.BigEndian ? BinaryPrimitives.ReadUInt32BigEndian(bytes[(p + def.Time)..]) :
                    BinaryPrimitives.ReadUInt32LittleEndian(bytes[(p + def.Time)..]);
            if (def.Heart >= 0 && (shortTime || def.Time >= 0) && stamp is uint t && t != uint.MaxValue &&
                bytes[p + def.Heart - omitted] is > 0 and < 255)
            {
                start ??= t;
                int seconds = (int)((long)t - start.Value);
                if (seconds >= 0 && (points.Count == 0 || seconds > points[^1].Second))
                {
                    if (points.Count >= 604800) throw new InvalidDataException();
                    points.Add(new(seconds, bytes[p + def.Heart - omitted]));
                }
            }
            p += def.Size - omitted;
        }
        return points.ToArray();
    }
}
