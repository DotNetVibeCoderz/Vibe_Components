using System.Buffers.Binary;
using System.Collections.Concurrent;
using OilGas.Core.Data;
using OilGas.Historian.Codecs;

namespace OilGas.Historian;

/// <summary>Raw archive storage keyed by tag. Implementations are thread-safe.</summary>
public interface ITimeSeriesStore : IDisposable
{
    IReadOnlyCollection<string> Tags { get; }
    /// <summary>Append an archived sample. Returns false if rejected (older than the last stored sample for file stores).</summary>
    bool Append(string tag, in Sample sample);
    /// <summary>Samples with from ≤ time ≤ to, in time order.</summary>
    List<Sample> Read(string tag, DateTime from, DateTime to);
    /// <summary>Last sample with time ≤ t.</summary>
    Sample? AtOrBefore(string tag, DateTime t);
    /// <summary>First sample with time ≥ t.</summary>
    Sample? AtOrAfter(string tag, DateTime t);
    Sample? Last(string tag);
    long Count(string tag);
    /// <summary>Delete samples older than <paramref name="cutoff"/>; returns the number removed.</summary>
    long RemoveBefore(string tag, DateTime cutoff);
    void Flush();
}

/// <summary>Growable struct-of-arrays sample buffer (sorted by time).</summary>
internal sealed class SampleBuffer
{
    public long[] Ticks = new long[64];
    public double[] Values = new double[64];
    public byte[] Qualities = new byte[64];
    public int Count;

    public long LastTicks => Count > 0 ? Ticks[Count - 1] : long.MinValue;

    public void Add(in Sample s)
    {
        long t = s.Time.Ticks;
        if (Count == Ticks.Length) Grow();
        int pos = Count;
        if (Count > 0 && t < Ticks[Count - 1])
        {
            pos = UpperBound(t);
            Array.Copy(Ticks, pos, Ticks, pos + 1, Count - pos);
            Array.Copy(Values, pos, Values, pos + 1, Count - pos);
            Array.Copy(Qualities, pos, Qualities, pos + 1, Count - pos);
        }
        Ticks[pos] = t; Values[pos] = s.Value; Qualities[pos] = (byte)s.Quality;
        Count++;
    }

    private void Grow()
    {
        int n = Ticks.Length * 2;
        Array.Resize(ref Ticks, n); Array.Resize(ref Values, n); Array.Resize(ref Qualities, n);
    }

    /// <summary>First index with ticks ≥ t.</summary>
    public int LowerBound(long t)
    {
        int lo = 0, hi = Count;
        while (lo < hi) { int m = (lo + hi) >>> 1; if (Ticks[m] < t) lo = m + 1; else hi = m; }
        return lo;
    }

    /// <summary>First index with ticks &gt; t.</summary>
    public int UpperBound(long t)
    {
        int lo = 0, hi = Count;
        while (lo < hi) { int m = (lo + hi) >>> 1; if (Ticks[m] <= t) lo = m + 1; else hi = m; }
        return lo;
    }

    public Sample At(int i) => new(new DateTime(Ticks[i], DateTimeKind.Utc), Values[i], (Quality)Qualities[i]);

    public void ReadRange(long from, long to, List<Sample> dest)
    {
        int a = LowerBound(from), b = UpperBound(to);
        for (int i = a; i < b; i++) dest.Add(At(i));
    }

    public Sample? AtOrBefore(long t) { int i = UpperBound(t) - 1; return i >= 0 ? At(i) : null; }
    public Sample? AtOrAfter(long t) { int i = LowerBound(t); return i < Count ? At(i) : null; }

    public int RemoveBefore(long cutoff)
    {
        int k = LowerBound(cutoff);
        if (k == 0) return 0;
        Array.Copy(Ticks, k, Ticks, 0, Count - k);
        Array.Copy(Values, k, Values, 0, Count - k);
        Array.Copy(Qualities, k, Qualities, 0, Count - k);
        Count -= k;
        return k;
    }

    public void Clear() => Count = 0;
}

/// <summary>In-memory archive (struct-of-arrays per tag; supports out-of-order inserts).</summary>
public sealed class MemoryTimeSeriesStore : ITimeSeriesStore
{
    private readonly ConcurrentDictionary<string, SampleBuffer> _series = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<string> Tags => [.. _series.Keys];

    private SampleBuffer Get(string tag) => _series.GetOrAdd(tag, _ => new SampleBuffer());

    public bool Append(string tag, in Sample sample)
    {
        var b = Get(tag);
        lock (b) b.Add(sample);
        return true;
    }

    public List<Sample> Read(string tag, DateTime from, DateTime to)
    {
        var r = new List<Sample>();
        if (!_series.TryGetValue(tag, out var b)) return r;
        lock (b) b.ReadRange(from.Ticks, to.Ticks, r);
        return r;
    }

    public Sample? AtOrBefore(string tag, DateTime t)
    {
        if (!_series.TryGetValue(tag, out var b)) return null;
        lock (b) return b.AtOrBefore(t.Ticks);
    }

    public Sample? AtOrAfter(string tag, DateTime t)
    {
        if (!_series.TryGetValue(tag, out var b)) return null;
        lock (b) return b.AtOrAfter(t.Ticks);
    }

    public Sample? Last(string tag)
    {
        if (!_series.TryGetValue(tag, out var b)) return null;
        lock (b) return b.Count > 0 ? b.At(b.Count - 1) : null;
    }

    public long Count(string tag)
    {
        if (!_series.TryGetValue(tag, out var b)) return 0;
        lock (b) return b.Count;
    }

    public long RemoveBefore(string tag, DateTime cutoff)
    {
        if (!_series.TryGetValue(tag, out var b)) return 0;
        lock (b) return b.RemoveBefore(cutoff.Ticks);
    }

    public void Flush() { }
    public void Dispose() { }
}

/// <summary>Index entry of a stored chunk.</summary>
public readonly record struct ChunkInfo(long Offset, int Count, long StartTicks, long EndTicks, int PayloadLength, double Min, double Max);

/// <summary>
/// File-backed archive: one file per tag holding a sequence of Gorilla-compressed chunks
/// (<see cref="GorillaCodec"/>). Each chunk header carries count, time range and min/max, forming an index used
/// to skip chunks outside a query range. A sidecar <c>.ogtx</c> index is written on flush and validated against
/// the data file length on open (rebuilt by scanning chunk headers when stale). Recent samples are buffered in a
/// per-tag head and written as a chunk every <see cref="ChunkSize"/> samples or on <see cref="Flush"/>.
/// Samples must be appended in time order per tag.
/// </summary>
public sealed class FileTimeSeriesStore : ITimeSeriesStore
{
    private const uint FileMagic = 0x5354474F;  // "OGTS"
    private const uint ChunkMagic = 0x4B4E4843; // "CHNK"
    private const uint IndexMagic = 0x5854474F; // "OGTX"
    private const int ChunkHeaderSize = 44;
    private const ushort Version = 1;

    private sealed class TagFile
    {
        public required string Tag;
        public required string Path;
        public readonly List<ChunkInfo> Chunks = [];
        public readonly SampleBuffer Head = new();
        public long FileLength;
        public long Count;
        public long LastTicks = long.MinValue;
        public bool IndexDirty;
    }

    private readonly ConcurrentDictionary<string, TagFile> _files = new(StringComparer.OrdinalIgnoreCase);

    public FileTimeSeriesStore(string directory, int chunkSize = 4096)
    {
        Directory.CreateDirectory(directory);
        RootDirectory = directory;
        ChunkSize = Math.Max(16, chunkSize);
        foreach (var path in System.IO.Directory.GetFiles(directory, "*.ogts")) Open(path);
    }

    public string RootDirectory { get; }
    public int ChunkSize { get; }
    public IReadOnlyCollection<string> Tags => [.. _files.Keys];

    /// <summary>Chunk index of a tag (for diagnostics).</summary>
    public IReadOnlyList<ChunkInfo> GetChunks(string tag)
    {
        if (!_files.TryGetValue(tag, out var f)) return [];
        lock (f) return [.. f.Chunks];
    }

    private static string Sanitize(string tag)
    {
        var chars = tag.ToCharArray();
        var invalid = Path.GetInvalidFileNameChars();
        for (int i = 0; i < chars.Length; i++) if (Array.IndexOf(invalid, chars[i]) >= 0 || chars[i] == ' ') chars[i] = '_';
        // deterministic suffix (string.GetHashCode is randomized per process) to keep distinct tags distinct
        uint fnv = 2166136261;
        foreach (var c in tag.ToUpperInvariant()) { fnv ^= c; fnv *= 16777619; }
        return new string(chars) + "_" + fnv.ToString("x8");
    }

    private TagFile GetOrCreate(string tag) => _files.GetOrAdd(tag, t =>
    {
        var path = Path.Combine(RootDirectory, Sanitize(t) + ".ogts");
        var tf = new TagFile { Tag = t, Path = path };
        if (!File.Exists(path))
        {
            using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            var nameBytes = System.Text.Encoding.UTF8.GetBytes(t);
            Span<byte> hdr = stackalloc byte[10];
            BinaryPrimitives.WriteUInt32LittleEndian(hdr, FileMagic);
            BinaryPrimitives.WriteUInt16LittleEndian(hdr[4..], Version);
            BinaryPrimitives.WriteUInt16LittleEndian(hdr[6..], 0);
            BinaryPrimitives.WriteUInt16LittleEndian(hdr[8..], (ushort)nameBytes.Length);
            fs.Write(hdr);
            fs.Write(nameBytes);
            tf.FileLength = fs.Length;
        }
        return tf;
    });

    private void Open(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> hdr = stackalloc byte[10];
        if (fs.Read(hdr) < 10 || BinaryPrimitives.ReadUInt32LittleEndian(hdr) != FileMagic) return;
        int nameLen = BinaryPrimitives.ReadUInt16LittleEndian(hdr[8..]);
        var nameBytes = new byte[nameLen];
        fs.ReadExactly(nameBytes);
        var tag = System.Text.Encoding.UTF8.GetString(nameBytes);
        var tf = new TagFile { Tag = tag, Path = path, FileLength = fs.Length };
        if (!TryLoadIndex(tf)) ScanChunks(tf, fs, 10 + nameLen);
        foreach (var c in tf.Chunks) tf.Count += c.Count;
        if (tf.Chunks.Count > 0) tf.LastTicks = tf.Chunks[^1].EndTicks;
        _files[tag] = tf;
    }

    private static void ScanChunks(TagFile tf, FileStream fs, long pos)
    {
        Span<byte> h = stackalloc byte[ChunkHeaderSize];
        tf.Chunks.Clear();
        while (pos + ChunkHeaderSize <= fs.Length)
        {
            fs.Position = pos;
            fs.ReadExactly(h);
            if (BinaryPrimitives.ReadUInt32LittleEndian(h) != ChunkMagic) break;
            var ci = ParseHeader(h, pos);
            if (pos + ChunkHeaderSize + ci.PayloadLength > fs.Length) break; // torn write
            tf.Chunks.Add(ci);
            pos += ChunkHeaderSize + ci.PayloadLength;
        }
        tf.FileLength = pos;
        tf.IndexDirty = true;
    }

    private static ChunkInfo ParseHeader(ReadOnlySpan<byte> h, long offset) => new(
        offset,
        BinaryPrimitives.ReadInt32LittleEndian(h[4..]),
        BinaryPrimitives.ReadInt64LittleEndian(h[8..]),
        BinaryPrimitives.ReadInt64LittleEndian(h[16..]),
        BinaryPrimitives.ReadInt32LittleEndian(h[24..]),
        BinaryPrimitives.ReadDoubleLittleEndian(h[28..]),
        BinaryPrimitives.ReadDoubleLittleEndian(h[36..]));

    private static string IndexPath(TagFile tf) => Path.ChangeExtension(tf.Path, ".ogtx");

    private static bool TryLoadIndex(TagFile tf)
    {
        var ip = IndexPath(tf);
        if (!File.Exists(ip)) return false;
        try
        {
            var bytes = File.ReadAllBytes(ip);
            if (bytes.Length < 16 || BinaryPrimitives.ReadUInt32LittleEndian(bytes) != IndexMagic) return false;
            long dataLen = BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(4));
            int n = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(12));
            if (dataLen != tf.FileLength || bytes.Length != 16 + n * 52) return false;
            for (int i = 0; i < n; i++)
            {
                var s = bytes.AsSpan(16 + i * 52);
                long off = BinaryPrimitives.ReadInt64LittleEndian(s);
                tf.Chunks.Add(ParseHeader(s[8..], off));
            }
            return true;
        }
        catch (IOException) { return false; }
    }

    private static void SaveIndex(TagFile tf)
    {
        var bytes = new byte[16 + tf.Chunks.Count * 52];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, IndexMagic);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(4), tf.FileLength);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), tf.Chunks.Count);
        for (int i = 0; i < tf.Chunks.Count; i++)
        {
            var s = bytes.AsSpan(16 + i * 52);
            var c = tf.Chunks[i];
            BinaryPrimitives.WriteInt64LittleEndian(s, c.Offset);
            WriteHeader(s[8..], c);
        }
        File.WriteAllBytes(IndexPath(tf), bytes);
        tf.IndexDirty = false;
    }

    private static void WriteHeader(Span<byte> h, in ChunkInfo c)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(h, ChunkMagic);
        BinaryPrimitives.WriteInt32LittleEndian(h[4..], c.Count);
        BinaryPrimitives.WriteInt64LittleEndian(h[8..], c.StartTicks);
        BinaryPrimitives.WriteInt64LittleEndian(h[16..], c.EndTicks);
        BinaryPrimitives.WriteInt32LittleEndian(h[24..], c.PayloadLength);
        BinaryPrimitives.WriteDoubleLittleEndian(h[28..], c.Min);
        BinaryPrimitives.WriteDoubleLittleEndian(h[36..], c.Max);
    }

    public bool Append(string tag, in Sample sample)
    {
        var tf = GetOrCreate(tag);
        lock (tf)
        {
            long t = sample.Time.Ticks;
            if (t < tf.LastTicks) return false;
            tf.Head.Add(sample);
            tf.LastTicks = t;
            tf.Count++;
            if (tf.Head.Count >= ChunkSize) WriteHead(tf);
        }
        return true;
    }

    private static void WriteHead(TagFile tf)
    {
        var h = tf.Head;
        if (h.Count == 0) return;
        var payload = GorillaCodec.Encode(h.Ticks.AsSpan(0, h.Count), h.Values.AsSpan(0, h.Count), h.Qualities.AsSpan(0, h.Count));
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        for (int i = 0; i < h.Count; i++) { double v = h.Values[i]; if (v < min) min = v; if (v > max) max = v; }
        var ci = new ChunkInfo(tf.FileLength, h.Count, h.Ticks[0], h.Ticks[h.Count - 1], payload.Length, min, max);
        Span<byte> header = stackalloc byte[ChunkHeaderSize];
        WriteHeader(header, ci);
        using (var fs = new FileStream(tf.Path, FileMode.Open, FileAccess.Write, FileShare.Read))
        {
            fs.Position = tf.FileLength;
            fs.Write(header);
            fs.Write(payload);
            fs.SetLength(fs.Position);
            tf.FileLength = fs.Position;
        }
        tf.Chunks.Add(ci);
        tf.IndexDirty = true;
        h.Clear();
    }

    private static Sample[] ReadChunk(TagFile tf, in ChunkInfo c)
    {
        var buf = new byte[c.PayloadLength];
        using (var fs = new FileStream(tf.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            fs.Position = c.Offset + ChunkHeaderSize;
            fs.ReadExactly(buf);
        }
        return GorillaCodec.Decode(buf, c.Count);
    }

    public List<Sample> Read(string tag, DateTime from, DateTime to)
    {
        var r = new List<Sample>();
        if (!_files.TryGetValue(tag, out var tf)) return r;
        long a = from.Ticks, b = to.Ticks;
        lock (tf)
        {
            foreach (var c in tf.Chunks)
            {
                if (c.EndTicks < a || c.StartTicks > b) continue; // index skip
                foreach (var s in ReadChunk(tf, c))
                    if (s.Time.Ticks >= a && s.Time.Ticks <= b) r.Add(s);
            }
            tf.Head.ReadRange(a, b, r);
        }
        return r;
    }

    public Sample? AtOrBefore(string tag, DateTime t)
    {
        if (!_files.TryGetValue(tag, out var tf)) return null;
        long x = t.Ticks;
        lock (tf)
        {
            var h = tf.Head.AtOrBefore(x);
            if (h is not null) return h;
            for (int i = tf.Chunks.Count - 1; i >= 0; i--)
            {
                var c = tf.Chunks[i];
                if (c.StartTicks > x) continue;
                var arr = ReadChunk(tf, c);
                for (int k = arr.Length - 1; k >= 0; k--) if (arr[k].Time.Ticks <= x) return arr[k];
            }
        }
        return null;
    }

    public Sample? AtOrAfter(string tag, DateTime t)
    {
        if (!_files.TryGetValue(tag, out var tf)) return null;
        long x = t.Ticks;
        lock (tf)
        {
            foreach (var c in tf.Chunks)
            {
                if (c.EndTicks < x) continue;
                foreach (var s in ReadChunk(tf, c)) if (s.Time.Ticks >= x) return s;
            }
            return tf.Head.AtOrAfter(x);
        }
    }

    public Sample? Last(string tag)
    {
        if (!_files.TryGetValue(tag, out var tf)) return null;
        lock (tf)
        {
            if (tf.Head.Count > 0) return tf.Head.At(tf.Head.Count - 1);
            if (tf.Chunks.Count == 0) return null;
            var arr = ReadChunk(tf, tf.Chunks[^1]);
            return arr[^1];
        }
    }

    public long Count(string tag)
    {
        if (!_files.TryGetValue(tag, out var tf)) return 0;
        lock (tf) return tf.Count;
    }

    /// <summary>Removes whole chunks older than the cutoff and trims the boundary chunk, compacting the file.</summary>
    public long RemoveBefore(string tag, DateTime cutoff)
    {
        if (!_files.TryGetValue(tag, out var tf)) return 0;
        long x = cutoff.Ticks;
        lock (tf)
        {
            long removed = tf.Head.RemoveBefore(x);
            if (tf.Chunks.Count == 0 || tf.Chunks[0].StartTicks >= x) { tf.Count -= removed; return removed; }
            var keep = new List<(ChunkInfo Info, byte[] Payload)>();
            foreach (var c in tf.Chunks)
            {
                if (c.EndTicks < x) { removed += c.Count; continue; }
                if (c.StartTicks >= x)
                {
                    var buf = new byte[c.PayloadLength];
                    using (var fs = new FileStream(tf.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) { fs.Position = c.Offset + ChunkHeaderSize; fs.ReadExactly(buf); }
                    keep.Add((c, buf));
                    continue;
                }
                var samples = ReadChunk(tf, c);
                var kept = Array.FindAll(samples, s => s.Time.Ticks >= x);
                removed += samples.Length - kept.Length;
                var payload = GorillaCodec.Encode(kept);
                double min = double.PositiveInfinity, max = double.NegativeInfinity;
                foreach (var s in kept) { if (s.Value < min) min = s.Value; if (s.Value > max) max = s.Value; }
                keep.Add((new ChunkInfo(0, kept.Length, kept[0].Time.Ticks, kept[^1].Time.Ticks, payload.Length, min, max), payload));
            }
            // rewrite file
            var tmp = tf.Path + ".tmp";
            long headerLen;
            using (var src = new FileStream(tf.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                Span<byte> hdr = stackalloc byte[10];
                src.ReadExactly(hdr);
                headerLen = 10 + BinaryPrimitives.ReadUInt16LittleEndian(hdr[8..]);
            }
            var fileHeader = new byte[headerLen];
            using (var src = new FileStream(tf.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) src.ReadExactly(fileHeader);
            tf.Chunks.Clear();
            using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write))
            {
                dst.Write(fileHeader);
                Span<byte> h = stackalloc byte[ChunkHeaderSize];
                foreach (var (info, payload) in keep)
                {
                    var ci = info with { Offset = dst.Position };
                    WriteHeader(h, ci);
                    dst.Write(h);
                    dst.Write(payload);
                    tf.Chunks.Add(ci);
                }
                tf.FileLength = dst.Position;
            }
            File.Move(tmp, tf.Path, overwrite: true);
            tf.Count -= removed;
            SaveIndex(tf);
            return removed;
        }
    }

    /// <summary>Write buffered head samples as chunks and persist the index.</summary>
    public void Flush()
    {
        foreach (var tf in _files.Values)
            lock (tf)
            {
                WriteHead(tf);
                if (tf.IndexDirty) SaveIndex(tf);
            }
    }

    public void Dispose() => Flush();
}
