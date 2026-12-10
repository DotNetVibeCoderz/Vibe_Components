namespace OilGas.Gallery.Shared;

/// <summary>Presentation metadata for a stratum of the Gallery's depth column.</summary>
public sealed record StratumInfo(Stratum Stratum, string Name, string NameId, string Depth, string Litho, string Description);

/// <summary>The Gallery's use-case catalog, ordered from surface facilities down to the platform "basement".</summary>
public static class Catalog
{
    public static IReadOnlyList<StratumInfo> Strata { get; } =
    [
        new(Stratum.Surface, "Digital oilfield", "Lapangan digital", "0", "litho-surface", "SCADA, historian, digital twin, maintenance and AI"),
        new(Stratum.Midstream, "Midstream", "Midstream", "50", "litho-midstream", "Pipelines, flow assurance and maps"),
        new(Stratum.Downstream, "Downstream", "Downstream", "100", "litho-downstream", "Process plants and refineries"),
        new(Stratum.Overburden, "Drilling", "Pemboran", "1k", "litho-shale", "Well planning, torque & drag, hydraulics, well control"),
        new(Stratum.Reservoir, "Reservoir & production", "Reservoir & produksi", "2k", "litho-sand", "PVT, logs, nodal analysis, decline, simulation"),
        new(Stratum.Deep, "Exploration", "Eksplorasi", "3k", "litho-carbonate", "Seismic, SEG-Y, geological modelling"),
        new(Stratum.Basement, "Platform", "Platform", "4k", "litho-basement", "Rust native engine, units and plugins"),
    ];

    private static readonly List<Demo> _demos = [];

    /// <summary>All registered demos.</summary>
    public static IReadOnlyList<Demo> Demos
    {
        get
        {
            if (_demos.Count == 0)
                lock (_demos)
                    if (_demos.Count == 0) _demos.AddRange(DemoRegistry.Create());
            return _demos;
        }
    }

    public static IEnumerable<Demo> In(Stratum s) => Demos.Where(d => d.Stratum == s);

    public static Demo? Find(string slugOrTag) =>
        Demos.FirstOrDefault(d => d.Slug.Equals(slugOrTag, StringComparison.OrdinalIgnoreCase) || d.Tag.Equals(slugOrTag, StringComparison.OrdinalIgnoreCase));

    public static StratumInfo Info(Stratum s) => Strata.First(x => x.Stratum == s);
}
