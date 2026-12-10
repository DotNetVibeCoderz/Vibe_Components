using OilGas.Core.Plugins;

namespace OilGasPlugin1;

/// <summary>
/// An OilGas.Net plugin. Drop the built DLL in a folder and load it with
/// <c>new PluginHost().LoadFromDirectory(folder)</c>.
/// </summary>
public sealed class Plugin : IOilGasPlugin
{
    public PluginInfo Info { get; } = new("oilgasplugin1", "OilGasPlugin1", "1.0.0", "Example calculators", "Drilling");

    public void Initialize(IPluginHost host)
    {
        // Hydrostatic pressure: P [psi] = 0.052 × MW [ppg] × TVD [ft]
        host.RegisterCalculator("hydrostatic", inputs => new Dictionary<string, double>
        {
            ["pressure_psi"] = 0.052 * inputs["mud_weight_ppg"] * inputs["tvd_ft"]
        });

        // Equivalent mud weight from a pressure at depth
        host.RegisterCalculator("emw", inputs => new Dictionary<string, double>
        {
            ["emw_ppg"] = inputs["pressure_psi"] / (0.052 * inputs["tvd_ft"])
        });
    }
}
