namespace CivilEngineering.Gallery.Shared;

/// <summary>
/// A gallery sample. Subclasses live in one file each (Samples/&lt;Domain&gt;/&lt;Name&gt;Sample.cs), which is embedded in the
/// assembly: <see cref="Code"/> shows that file's usings and the source of <see cref="Run"/>, so the code a user reads is
/// the code that ran.
/// </summary>
public abstract class Sample
{
    private string? _code;

    /// <summary>Stable URL-friendly id.</summary>
    public abstract string Id { get; }
    public abstract SampleCategory Category { get; }
    public abstract LocalizedText Title { get; }
    public abstract LocalizedText Summary { get; }

    /// <summary>Background, method and references in Markdown (About tab).</summary>
    public abstract LocalizedText About { get; }
    public virtual IReadOnlyList<string> Tags => [];
    public virtual IReadOnlyList<SampleParameter> Parameters => [];

    /// <summary>Runs the sample. Thread-safe and deterministic: the same arguments give the same result.</summary>
    public abstract SampleResult Run(SampleArguments p);

    /// <summary>C# source shown to the user: the usings and the Run method (with its helpers) of this sample's file.</summary>
    public string Code => _code ??= SampleSource.Extract(GetType());

    /// <summary>Repository path of the sample's source file.</summary>
    public string SourcePath => $"gallery/CivilEngineering.Gallery.Shared/Samples/{GetType().Namespace!.Split('.')[^1]}/{GetType().Name}.cs";
}
