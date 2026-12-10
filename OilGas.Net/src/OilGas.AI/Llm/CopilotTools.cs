using System.Buffers;
using System.Text;
using System.Text.Json;
using OilGas.AI.Domain;

namespace OilGas.AI.Llm;

/// <summary>Ready-made copilot tools wired to the OilGas.AI models.</summary>
public static class CopilotTools
{
    private static string Json(Action<Utf8JsonWriter> write)
    {
        var buf = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buf)) { w.WriteStartObject(); write(w); w.WriteEndObject(); }
        return Encoding.UTF8.GetString(buf.WrittenSpan);
    }

    private static double Num(JsonElement e, string name, double fallback = double.NaN) =>
        e.TryGetProperty(name, out var v) && v.TryGetDouble(out var d) ? d : double.IsNaN(fallback) ? throw new ArgumentException($"Missing numeric argument '{name}'.") : fallback;

    /// <summary>Arps decline forecast tool: qi, di (1/day), b, days → rates and cumulative.</summary>
    public static CopilotTool ArpsForecast() => new(
        "arps_decline_forecast",
        "Forecast oil/gas rate with Arps decline. Returns rate at the horizon and cumulative production.",
        """{"type":"object","properties":{"qi":{"type":"number","description":"Initial rate (per day)"},"di":{"type":"number","description":"Initial nominal decline per day"},"b":{"type":"number","description":"Arps b-factor 0..2"},"days":{"type":"number","description":"Forecast horizon in days"}},"required":["qi","di","b","days"]}""",
        a =>
        {
            var p = new ArpsParameters(Num(a, "qi"), Num(a, "di"), Num(a, "b"));
            double days = Num(a, "days");
            return Json(w =>
            {
                w.WriteNumber("rate_at_horizon", Math.Round(p.Rate(days), 3));
                w.WriteNumber("cumulative", Math.Round(p.Cumulative(days), 1));
                w.WriteNumber("days", days);
            });
        });

    /// <summary>ESP failure-risk tool backed by an <see cref="EquipmentFailurePredictor"/>.</summary>
    public static CopilotTool EspFailureRisk(EquipmentFailurePredictor model) => new(
        "esp_failure_risk",
        "Estimate probability that an electric submersible pump fails soon from condition data.",
        """{"type":"object","properties":{"vibration":{"type":"number","description":"mm/s"},"current":{"type":"number","description":"motor amps"},"temperature":{"type":"number","description":"motor temperature degF"},"intake_pressure":{"type":"number","description":"psi"},"frequency":{"type":"number","description":"Hz"}},"required":["vibration","current","temperature","intake_pressure","frequency"]}""",
        a =>
        {
            double p = model.FailureProbability(new EquipmentCondition(Num(a, "vibration"), Num(a, "current"), Num(a, "temperature"), Num(a, "intake_pressure"), Num(a, "frequency")));
            return Json(w =>
            {
                w.WriteNumber("failure_probability", Math.Round(p, 4));
                w.WriteString("risk", p > 0.7 ? "high" : p > 0.35 ? "medium" : "low");
            });
        });

    /// <summary>ROP optimisation tool backed by a <see cref="RopOptimizer"/>.</summary>
    public static CopilotTool OptimizeRop(RopOptimizer model) => new(
        "optimize_rop",
        "Recommend WOB (klbf) and RPM maximising rate of penetration for given formation and hydraulics.",
        """{"type":"object","properties":{"wob":{"type":"number"},"rpm":{"type":"number"},"flow_rate":{"type":"number","description":"gpm"},"depth":{"type":"number","description":"ft"},"ucs":{"type":"number","description":"rock strength psi"},"mud_weight":{"type":"number","description":"ppg"},"wob_max":{"type":"number"},"rpm_max":{"type":"number"}},"required":["flow_rate","depth","ucs","mud_weight"]}""",
        a =>
        {
            var c = new DrillingConditions(Num(a, "wob", 20), Num(a, "rpm", 120), Num(a, "flow_rate"), Num(a, "depth"), Num(a, "ucs"), Num(a, "mud_weight"));
            var r = model.Optimize(c, (5, Num(a, "wob_max", 50)), (60, Num(a, "rpm_max", 220)));
            return Json(w =>
            {
                w.WriteNumber("wob_klbf", Math.Round(r.Wob, 1));
                w.WriteNumber("rpm", Math.Round(r.Rpm));
                w.WriteNumber("predicted_rop_ft_h", Math.Round(r.PredictedRop, 1));
                w.WriteNumber("baseline_rop_ft_h", Math.Round(r.BaselineRop, 1));
                w.WriteNumber("improvement_percent", Math.Round(r.ImprovementPercent, 1));
            });
        });

    /// <summary>Permeability-from-logs tool backed by a <see cref="ReservoirPropertyPredictor"/>.</summary>
    public static CopilotTool PredictPermeability(ReservoirPropertyPredictor model) => new(
        "predict_permeability",
        "Predict permeability (mD) from porosity (fraction) and gamma ray (API), optionally bulk density and resistivity.",
        """{"type":"object","properties":{"porosity":{"type":"number"},"gamma_ray":{"type":"number"},"bulk_density":{"type":"number"},"resistivity":{"type":"number"}},"required":["porosity","gamma_ray"]}""",
        a =>
        {
            var k = model.PredictPermeability(new LogSample(Num(a, "porosity"), Num(a, "gamma_ray"), Num(a, "bulk_density", double.NegativeInfinity) is var d && double.IsFinite(d) ? d : double.NaN,
                Num(a, "resistivity", double.NegativeInfinity) is var r && double.IsFinite(r) ? r : double.NaN));
            return Json(w => w.WriteNumber("permeability_md", Math.Round(k, 3)));
        });

    /// <summary>Registry with the Arps tool plus model-backed tools for any models supplied.</summary>
    public static ToolRegistry CreateDefault(EquipmentFailurePredictor? esp = null, RopOptimizer? rop = null, ReservoirPropertyPredictor? perm = null)
    {
        // Models not supplied by the caller fall back to the built-in models trained on synthetic field data,
        // so the default copilot always has the full engineering toolset.
        return new ToolRegistry()
            .Register(ArpsForecast())
            .Register(EspFailureRisk(esp ?? EquipmentFailurePredictor.TrainSynthetic()))
            .Register(OptimizeRop(rop ?? RopOptimizer.TrainSynthetic()))
            .Register(PredictPermeability(perm ?? ReservoirPropertyPredictor.TrainSynthetic()));
    }
}
