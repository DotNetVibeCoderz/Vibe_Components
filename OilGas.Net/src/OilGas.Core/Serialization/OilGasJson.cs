using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace OilGas.Core.Serialization;

/// <summary>Shared JSON options (camelCase, enums as strings, NaN-tolerant).</summary>
public static class OilGasJson
{
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection resolver is opt-in via Serialize/Deserialize which are annotated.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Reflection resolver is opt-in via Serialize/Deserialize which are annotated.")]
    private static JsonSerializerOptions Create() => new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver()
    };

    public static JsonSerializerOptions Options { get; } = Create();

    [RequiresUnreferencedCode("Reflection-based JSON. Use a JsonSerializerContext for AOT.")]
    [RequiresDynamicCode("Reflection-based JSON.")]
    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    [RequiresUnreferencedCode("Reflection-based JSON. Use a JsonSerializerContext for AOT.")]
    [RequiresDynamicCode("Reflection-based JSON.")]
    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}

/// <summary>Source-generated context for core types (AOT-safe).</summary>
[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals, UseStringEnumConverter = true)]
[JsonSerializable(typeof(Data.Sample))]
[JsonSerializable(typeof(Data.Sample[]))]
[JsonSerializable(typeof(Plugins.PluginInfo))]
[JsonSerializable(typeof(Dictionary<string, double>))]
public sealed partial class CoreJsonContext : JsonSerializerContext;
