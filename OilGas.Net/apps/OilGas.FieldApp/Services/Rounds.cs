using System.Text.Json;
using System.Text.Json.Serialization;
using OilGas.Gallery.Shared;

namespace OilGas.FieldApp.Services;

/// <summary>One checklist point with operating limits (ISA-18.2 style LoLo/Lo/Hi/HiHi; NaN = no limit).</summary>
/// <param name="ScadaTag">Optional SCADA tag shown next to the entry so the operator can compare field gauge vs. DCS.</param>
public sealed record CheckPoint(string Key, string Label, string Unit, double LoLo, double Lo, double Hi, double HiHi, string? ScadaTag = null)
{
    /// <summary>Normal inside Lo..Hi, Warn (amber) between Lo/LoLo or Hi/HiHi, Alarm (red) beyond LoLo/HiHi.</summary>
    public ReadoutState Evaluate(double v)
    {
        if (!double.IsFinite(v)) return ReadoutState.Normal;
        if ((!double.IsNaN(HiHi) && v >= HiHi) || (!double.IsNaN(LoLo) && v <= LoLo)) return ReadoutState.Alarm;
        if ((!double.IsNaN(Hi) && v >= Hi) || (!double.IsNaN(Lo) && v <= Lo)) return ReadoutState.Warn;
        return ReadoutState.Normal;
    }

    public string LimitText
    {
        get
        {
            static string F(double x) => double.IsNaN(x) ? "—" : x.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            return $"LL {F(LoLo)} · L {F(Lo)} · H {F(Hi)} · HH {F(HiHi)}";
        }
    }
}

/// <summary>An equipment item on the operator round; <see cref="AssetId"/> is the OilGas.AssetManagement asset.</summary>
public sealed record EquipmentRound(string AssetId, string Name, string Area, IReadOnlyList<CheckPoint> Points);

/// <summary>A reading taken on a round.</summary>
public sealed record RoundReading(string AssetId, string Key, double Value, ReadoutState State, string? WorkOrderId = null);

/// <summary>A completed (or in-progress) round, persisted as JSON.</summary>
public sealed class RoundRecord
{
    public string Id { get; set; } = $"RND-{DateTime.UtcNow:yyyyMMdd-HHmmss}";
    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedUtc { get; set; }
    public string Operator { get; set; } = "field-operator";
    public List<RoundReading> Readings { get; set; } = [];
    public int Abnormal => Readings.Count(r => r.State != ReadoutState.Normal);
}

/// <summary>The standard round for the DemoOilfield facility (asset ids match its registry).</summary>
public static class RoundTemplates
{
    private const double X = double.NaN;

    public static IReadOnlyList<EquipmentRound> Facility(int wells)
    {
        var list = new List<EquipmentRound>();
        for (int i = 1; i <= wells; i++)
        {
            string w = $"WELL-{i:00}";
            list.Add(new EquipmentRound($"ESP-{i:00}", $"{w} · ESP & wellhead", "Well pad",
            [
                new("WHP", "Wellhead pressure", "psi", X, 150, 1500, 1900, $"{w}.WHP"),
                new("AMPS", "ESP motor current", "A", X, 15, 78, 88, $"{w}.ESP.AMPS"),
                new("VIB", "ESP vibration (handheld)", "mm/s", X, X, 7, 11, $"{w}.ESP.VIB"),
                new("LEAK", "Stuffing box drips / min", "drip/min", X, X, 5, 20),
            ]));
        }
        list.Add(new EquipmentRound("SEP-01", "HP 3-phase separator", "Process", [
            new("PRES", "Pressure gauge", "psi", X, 180, 290, 320, "SEP-01.PRES"),
            new("LEVEL", "Sight-glass level", "%", 10, 20, 75, 88, "SEP-01.LEVEL"),
            new("TEMP", "Temperature", "degF", X, 80, 180, 200, "SEP-01.TEMP"),
        ]));
        list.Add(new EquipmentRound("COMP-01", "Gas export compressor", "Compression", [
            new("DISCH", "Discharge pressure", "psi", X, 900, 1300, X, "COMP-01.DISCH"),
            new("VIB", "Bearing vibration", "mm/s", X, X, 7, 11, "COMP-01.VIB"),
            new("LUBE", "Lube oil pressure", "psi", 25, 35, 80, X),
            new("LUBET", "Lube oil temperature", "degF", X, X, 180, 200),
        ]));
        list.Add(new EquipmentRound("PIPE-01", "Export pipeline · launcher", "Export", [
            new("POUT", "Outlet pressure", "psi", 500, 600, X, X, "PIPE-01.POUT"),
            new("CP", "Cathodic protection potential", "-mV", 750, 850, 1150, 1250),
        ]));
        return list;
    }
}

[JsonSerializable(typeof(List<RoundRecord>))]
[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
internal sealed partial class RoundsJson : JsonSerializerContext;

/// <summary>Local, offline store of rounds: <c>rounds.json</c> in the app data directory.</summary>
public sealed class RoundsStore
{
    private readonly string _path;
    private List<RoundRecord>? _cache;

    public RoundsStore() : this(Path.Combine(FileSystem.AppDataDirectory, "rounds.json")) { }

    public RoundsStore(string path) => _path = path;

    public string FilePath => _path;

    public IReadOnlyList<RoundRecord> All => _cache ??= Load();

    private List<RoundRecord> Load()
    {
        try
        {
            if (!File.Exists(_path)) return [];
            using var fs = File.OpenRead(_path);
            return JsonSerializer.Deserialize(fs, RoundsJson.Default.ListRoundRecord) ?? [];
        }
        catch (Exception ex) when (ex is JsonException or IOException) { return []; }
    }

    public void Save(RoundRecord round)
    {
        var all = _cache ??= Load();
        all.RemoveAll(r => r.Id == round.Id);
        all.Insert(0, round);
        if (all.Count > 200) all.RemoveRange(200, all.Count - 200);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(all, RoundsJson.Default.ListRoundRecord));
        File.Move(tmp, _path, overwrite: true);
    }
}
