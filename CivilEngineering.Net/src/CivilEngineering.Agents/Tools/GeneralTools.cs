using System.Text.Json.Nodes;
using CivilEngineering.AI.Tools;
using CivilEngineering.Core.Units;
using static CivilEngineering.Agents.Tools.ToolJson;

namespace CivilEngineering.Agents.Tools;

/// <summary>Discipline-neutral tools.</summary>
public static class GeneralTools
{
    /// <summary>Creates the tools.</summary>
    public static IReadOnlyList<Tool> Create() =>
    [
        EngineeringTool.Create("convert_units",
            "Converts a value between units with dimension checking: SI, MKS (kgf, tf) and imperial. Compound units such as kN/m2, kgf/cm2 or m3/s are accepted.",
            JsonSchema.Object()
                .Number("value", "Value to convert")
                .String("from", "Source unit, e.g. MPa")
                .String("to", "Target unit, e.g. kgf/cm2"),
            args =>
            {
                double v = args.GetRequiredDouble("value");
                string from = args.GetRequiredString("from"), to = args.GetRequiredString("to");
                return Write(new JsonObject { ["value"] = Num(v, 12), ["from"] = from, ["result"] = Num(UnitConverter.Convert(v, from, to), 8), ["to"] = to });
            }),
    ];
}
