using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.Loader;
using OilGas.Core.Events;

namespace OilGas.Core.Plugins;

/// <summary>Describes a plugin's identity.</summary>
public sealed record PluginInfo(string Id, string Name, string Version, string Description, string Category);

/// <summary>Contract implemented by OilGas.Net plugins (calculators, data readers, drivers, ...).</summary>
public interface IOilGasPlugin
{
    PluginInfo Info { get; }
    void Initialize(IPluginHost host);
}

/// <summary>A named calculator: dictionary of inputs → dictionary of outputs.</summary>
public delegate IReadOnlyDictionary<string, double> Calculator(IReadOnlyDictionary<string, double> inputs);

/// <summary>Services exposed to plugins by the host application.</summary>
public interface IPluginHost
{
    EventBus Events { get; }
    void RegisterCalculator(string name, Calculator calculator);
}

/// <summary>Default plugin host that keeps a registry of named calculators.</summary>
public sealed class PluginHost : IPluginHost
{
    private readonly Dictionary<string, Calculator> _calc = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<IOilGasPlugin> _plugins = [];

    public EventBus Events { get; } = new();
    public IReadOnlyList<IOilGasPlugin> Plugins => _plugins;
    public IReadOnlyCollection<string> Calculators => _calc.Keys;

    public void RegisterCalculator(string name, Calculator calculator) => _calc[name] = calculator;

    public IReadOnlyDictionary<string, double> Run(string calculator, IReadOnlyDictionary<string, double> inputs) =>
        _calc.TryGetValue(calculator, out var f) ? f(inputs) : throw new KeyNotFoundException($"Calculator '{calculator}' is not registered.");

    public void Register(IOilGasPlugin plugin)
    {
        plugin.Initialize(this);
        _plugins.Add(plugin);
    }

    /// <summary>Load all <see cref="IOilGasPlugin"/> implementations from assemblies in a folder (isolated, collectible load contexts).</summary>
    [RequiresUnreferencedCode("Plugin loading uses reflection and is not trim/AOT safe.")]
    [RequiresDynamicCode("Plugin loading uses reflection.")]
    public int LoadFromDirectory(string directory, string searchPattern = "*.dll")
    {
        int count = 0;
        foreach (var file in Directory.EnumerateFiles(directory, searchPattern))
        {
            var ctx = new AssemblyLoadContext(Path.GetFileNameWithoutExtension(file), isCollectible: true);
            Assembly asm;
            try { asm = ctx.LoadFromAssemblyPath(Path.GetFullPath(file)); }
            catch (BadImageFormatException) { continue; }
            foreach (var t in asm.GetExportedTypes())
            {
                if (t.IsAbstract || !typeof(IOilGasPlugin).IsAssignableFrom(t)) continue;
                if (Activator.CreateInstance(t) is IOilGasPlugin p) { Register(p); count++; }
            }
        }
        return count;
    }
}
