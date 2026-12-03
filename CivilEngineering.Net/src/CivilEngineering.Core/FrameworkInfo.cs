using System.Reflection;

namespace CivilEngineering.Core;

/// <summary>Framework identity, shown by the CLI, the gallery apps and generated files.</summary>
public static class FrameworkInfo
{
    public const string Name = "CivilEngineering.Net";
    public const string Tagline = "Complete Open BIM, GIS, Structural Analysis, Environmental Simulation & Digital Twin Framework for .NET";
    public const string CreditEnglish = "Made by Gravicode Studios, led by Kang Fadhil";
    public const string CreditIndonesian = "Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil";

    public static string Version { get; } =
        typeof(FrameworkInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "0.0.0";

    /// <summary>Author string written into exported files (IFC header, glTF asset.generator, DXF comments).</summary>
    public static string Generator => $"{Name} {Version}";
}
