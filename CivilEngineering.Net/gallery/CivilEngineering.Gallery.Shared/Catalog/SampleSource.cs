using System.Text;

namespace CivilEngineering.Gallery.Shared;

/// <summary>Reads embedded sample files.</summary>
internal static class SampleSource
{
    private const string RunSignature = "    public override SampleResult Run(SampleArguments p)";

    /// <summary>The complete source file of a sample type.</summary>
    public static string ReadFile(Type type)
    {
        string name = $"SampleSource/{type.Name}.cs";
        using var stream = type.Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded source '{name}' is missing. A sample's file must have the name of its class.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    /// <summary>Usings plus everything from Run to the end of the class, without the class indentation.</summary>
    public static string Extract(Type type)
    {
        string file = ReadFile(type);
        int run = file.IndexOf(RunSignature, StringComparison.Ordinal);
        if (run < 0) throw new InvalidOperationException($"{type.Name}.cs must contain '{RunSignature.Trim()}'.");
        var sb = new StringBuilder();
        foreach (var line in file.Split('\n'))
        {
            if (line.StartsWith("namespace", StringComparison.Ordinal)) break;
            if (line.StartsWith("using", StringComparison.Ordinal)) sb.Append(line).Append('\n');
        }
        if (sb.Length > 0) sb.Append('\n');
        string body = file[run..].TrimEnd();
        if (body.EndsWith('}')) body = body[..^1].TrimEnd(); // closing brace of the class
        foreach (var line in body.Split('\n'))
            sb.Append(line.StartsWith("    ", StringComparison.Ordinal) ? line[4..] : line).Append('\n');
        return sb.ToString().TrimEnd() + "\n";
    }
}
