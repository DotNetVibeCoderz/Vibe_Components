namespace OilGas.Exploration;

/// <summary>
/// ZGY volume source backed by the managed <see cref="ZgyReader"/> (uncompressed ZGY v2/v3, uncompressed bricks of v4).
/// Traces and inlines are read brick-wise on demand; <see cref="ReadVolume"/> loads (and caches) LOD 0.
/// </summary>
public sealed class ZgyVolumeSource : ISeismicVolumeSource
{
    private readonly string _path;
    private SeismicVolume? _vol;

    /// <summary>Open a ZGY file. Throws <see cref="NotSupportedException"/> for v1 or legacy "VCS" files.</summary>
    public ZgyVolumeSource(string path)
    {
        _path = path;
        Reader = new ZgyReader(path);
    }

    /// <summary>The underlying reader (headers, geometry, LODs, slices).</summary>
    public ZgyReader Reader { get; }
    public string Name => Path.GetFileName(_path);
    public int InlineCount => Reader.InlineCount;
    public int CrosslineCount => Reader.CrosslineCount;
    public int SampleCount => Reader.SampleCount;
    public double SampleIntervalMs => Reader.ZIncrement;
    public float[] ReadTrace(int inlineIndex, int crosslineIndex) =>
        _vol != null ? _vol.Trace(inlineIndex, crosslineIndex).ToArray() : Reader.ReadTrace(inlineIndex, crosslineIndex);
    public float[] ReadInline(int inlineIndex) => _vol != null ? _vol.InlineSlice(inlineIndex) : Reader.ReadInline(inlineIndex);
    public SeismicVolume ReadVolume() => _vol ??= Reader.ReadVolume();
    public void Dispose() { _vol = null; Reader.Dispose(); }
}

/// <summary>
/// Seam for reading OpenVDS data through an external binding. The OpenVDS SDK only exposes a C++ API (classes,
/// <c>std::string</c>, templates, exceptions) with no stable C ABI, so it cannot be called from .NET with
/// <c>[LibraryImport]</c>/P/Invoke. Implement this interface over a C shim you compile against the SDK, the OpenVDS
/// Python/Java bindings, or a service, and register it with <see cref="OpenVdsVolumeSource.BridgeFactory"/>.
/// Index arguments are 0-based positions along the inline, crossline and sample axes.
/// </summary>
public interface IVdsBridge : IDisposable
{
    int InlineCount { get; }
    int CrosslineCount { get; }
    int SampleCount { get; }
    double SampleIntervalMs { get; }
    double StartTimeMs { get; }
    /// <summary>Inline number of index 0 and the inline increment.</summary>
    (double First, double Step) InlineAnnotation { get; }
    /// <summary>Crossline number of index 0 and the crossline increment.</summary>
    (double First, double Step) CrosslineAnnotation { get; }
    /// <summary>Annotation ↔ world transform, if known.</summary>
    SurveyGeometry? Geometry { get; }
    /// <summary>Read the box [i0,i0+ni) × [j0,j0+nj) × [k0,k0+nk) as float, layout [inline][crossline][sample].</summary>
    void ReadSubset(int i0, int j0, int k0, int ni, int nj, int nk, Span<float> destination);
}

/// <summary>
/// OpenVDS (Bluware Volume Data Store) source. The VDS on-disk/object-store format is not publicly specified for direct
/// reading and OpenVDS has no C ABI, so OilGas.Net does not read VDS natively. Two supported routes:
/// <list type="number">
/// <item><b>SEG-Y export</b> (no code): convert with the free OpenVDS tool
/// <c>SEGYExport --vdsfile in.vds out.segy</c> (or <c>--url s3://bucket/key --connection "..."</c> for cloud
/// data), then open it with <see cref="FromSegyExport"/> (a <see cref="SegyVolumeSource"/>).</item>
/// <item><b>Bridge</b>: implement <see cref="IVdsBridge"/> over your own binding and either pass it to
/// <see cref="OpenVdsVolumeSource(IVdsBridge, string)"/> or set <see cref="BridgeFactory"/> so that
/// <see cref="OpenVdsVolumeSource(string, string?)"/> works with URLs.</item>
/// </list>
/// </summary>
public sealed class OpenVdsVolumeSource : ISeismicVolumeSource
{
    /// <summary>Actionable explanation used when no bridge is available.</summary>
    public const string GuidanceMessage =
        "OpenVDS cannot be read natively by OilGas.Net: the VDS format is not publicly specified and the OpenVDS SDK only " +
        "offers a C++ API (no C ABI), so it cannot be P/Invoked. Either (1) convert with the free OpenVDS tool " +
        "'SEGYExport --vdsfile in.vds out.segy' (or --url/--connection for cloud VDS) and open the result with " +
        "OpenVdsVolumeSource.FromSegyExport(\"out.segy\") / SegyVolumeSource, or (2) implement IVdsBridge over a C shim, " +
        "the OpenVDS Python/Java bindings or a service and set OpenVdsVolumeSource.BridgeFactory.";

    private readonly IVdsBridge _bridge;
    private readonly string _name;
    private SeismicVolume? _vol;

    /// <summary>Optional factory (url, connection string) → bridge used by the URL constructor.</summary>
    public static Func<string, string?, IVdsBridge>? BridgeFactory { get; set; }

    /// <summary>Open a VDS URL/path through <see cref="BridgeFactory"/>; throws <see cref="NotSupportedException"/> with <see cref="GuidanceMessage"/> if none is registered.</summary>
    public OpenVdsVolumeSource(string url, string? connectionString = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(url);
        var factory = BridgeFactory ?? throw new NotSupportedException(GuidanceMessage);
        _bridge = factory(url, connectionString) ?? throw new NotSupportedException(GuidanceMessage);
        _name = url;
    }

    /// <summary>Wrap an explicit bridge.</summary>
    public OpenVdsVolumeSource(IVdsBridge bridge, string name = "vds")
    {
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _name = name;
    }

    /// <summary>Open the SEG-Y written by OpenVDS <c>SEGYExport</c> (standard rev1 byte locations: IL 189, XL 193, CDP X/Y 181/185).</summary>
    public static ISeismicVolumeSource FromSegyExport(string segyPath, SegyHeaderMapping? mapping = null) => new SegyVolumeSource(segyPath, mapping);

    public string Name => _name;
    public int InlineCount => _bridge.InlineCount;
    public int CrosslineCount => _bridge.CrosslineCount;
    public int SampleCount => _bridge.SampleCount;
    public double SampleIntervalMs => _bridge.SampleIntervalMs;

    public float[] ReadTrace(int i, int j)
    {
        var r = new float[SampleCount];
        _bridge.ReadSubset(i, j, 0, 1, 1, SampleCount, r);
        return r;
    }

    public float[] ReadInline(int i)
    {
        var r = new float[CrosslineCount * SampleCount];
        _bridge.ReadSubset(i, 0, 0, 1, CrosslineCount, SampleCount, r);
        return r;
    }

    public SeismicVolume ReadVolume()
    {
        if (_vol != null) return _vol;
        var v = new SeismicVolume(InlineCount, CrosslineCount, SampleCount)
        {
            SampleIntervalMs = _bridge.SampleIntervalMs,
            StartTimeMs = _bridge.StartTimeMs,
            Geometry = _bridge.Geometry,
        };
        _bridge.ReadSubset(0, 0, 0, InlineCount, CrosslineCount, SampleCount, v.Data);
        var (il0, dil) = _bridge.InlineAnnotation;
        var (xl0, dxl) = _bridge.CrosslineAnnotation;
        for (int i = 0; i < v.InlineCount; i++) v.Inlines[i] = (int)System.Math.Round(il0 + i * dil);
        for (int j = 0; j < v.CrosslineCount; j++) v.Crosslines[j] = (int)System.Math.Round(xl0 + j * dxl);
        return _vol = v;
    }

    public void Dispose() { _vol = null; _bridge.Dispose(); }
}
