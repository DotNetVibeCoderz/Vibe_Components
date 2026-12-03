namespace CivilEngineering.AI.Rag;

/// <summary>A source document for retrieval.</summary>
/// <param name="Id">Stable id (file path, URL, GUID, IFC GlobalId, ...).</param>
/// <param name="Title">Human readable title, shown in citations.</param>
/// <param name="Text">Plain text or Markdown content.</param>
/// <param name="Source">Where it came from (path/URL), shown in citations.</param>
public sealed record Document(string Id, string Title, string Text, string? Source = null)
{
    /// <summary>Free-form metadata (discipline, project, revision, ...).</summary>
    public IReadOnlyDictionary<string, string> Metadata { get; init; } = new Dictionary<string, string>();
}

/// <summary>Loads documents from files. Register implementations with <see cref="DocumentLoaderRegistry"/>.</summary>
public interface IDocumentLoader
{
    /// <summary>True when this loader handles <paramref name="path"/> (usually by extension).</summary>
    bool CanLoad(string path);

    /// <summary>Loads one file into one or more documents.</summary>
    Task<IReadOnlyList<Document>> LoadAsync(string path, CancellationToken cancellationToken = default);
}

/// <summary>Loads <c>.txt</c>, <c>.md</c> and <c>.markdown</c> files. The title is the first Markdown H1, else the file name.</summary>
public sealed class TextDocumentLoader : IDocumentLoader
{
    private static readonly string[] Extensions = [".txt", ".md", ".markdown", ".text"];

    /// <inheritdoc />
    public bool CanLoad(string path)
    {
        var ext = Path.GetExtension(path);
        foreach (var e in Extensions)
            if (string.Equals(e, ext, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Document>> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        var text = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        return [new Document(Path.GetFullPath(path), TitleFrom(text) ?? Path.GetFileNameWithoutExtension(path), text, path)];
    }

    /// <summary>Returns the first Markdown level-1 heading, or null.</summary>
    public static string? TitleFrom(string text)
    {
        foreach (var raw in text.AsSpan().EnumerateLines())
        {
            var line = raw.Trim();
            if (line.StartsWith("# ")) return line[2..].Trim().ToString();
        }
        return null;
    }
}

/// <summary>
/// Adapter that turns any "file to text" function into a loader. This is the hook other modules use, e.g. the BIM module
/// can register <c>new DelegateDocumentLoader([".ifc"], (path, ct) =&gt; IfcSummary.DescribeAsync(path, ct))</c> to index IFC model summaries.
/// </summary>
public sealed class DelegateDocumentLoader : IDocumentLoader
{
    private readonly IReadOnlyList<string> _extensions;
    private readonly Func<string, CancellationToken, Task<string>> _toText;

    /// <summary>Creates the loader.</summary>
    /// <param name="extensions">Extensions including the dot, e.g. <c>.ifc</c>.</param>
    /// <param name="toText">Converts a file to indexable text (Markdown headings are honoured by the chunker).</param>
    public DelegateDocumentLoader(IReadOnlyList<string> extensions, Func<string, CancellationToken, Task<string>> toText)
    {
        ArgumentNullException.ThrowIfNull(extensions);
        ArgumentNullException.ThrowIfNull(toText);
        _extensions = extensions;
        _toText = toText;
    }

    /// <inheritdoc />
    public bool CanLoad(string path)
    {
        var ext = Path.GetExtension(path);
        foreach (var e in _extensions)
            if (string.Equals(e, ext, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Document>> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        var text = await _toText(path, cancellationToken).ConfigureAwait(false);
        return [new Document(Path.GetFullPath(path), TextDocumentLoader.TitleFrom(text) ?? Path.GetFileName(path), text, path)];
    }
}

/// <summary>Chooses a loader per file. Later registrations take precedence, so modules can override defaults.</summary>
public sealed class DocumentLoaderRegistry
{
    private readonly List<IDocumentLoader> _loaders = [new TextDocumentLoader()];

    /// <summary>Registers a loader (checked before earlier ones).</summary>
    public DocumentLoaderRegistry Register(IDocumentLoader loader)
    {
        ArgumentNullException.ThrowIfNull(loader);
        _loaders.Insert(0, loader);
        return this;
    }

    /// <summary>Finds a loader for <paramref name="path"/>, or null.</summary>
    public IDocumentLoader? Find(string path)
    {
        foreach (var l in _loaders)
            if (l.CanLoad(path)) return l;
        return null;
    }

    /// <summary>Loads one file; throws <see cref="NotSupportedException"/> when no loader matches.</summary>
    public Task<IReadOnlyList<Document>> LoadFileAsync(string path, CancellationToken cancellationToken = default) =>
        (Find(path) ?? throw new NotSupportedException($"No document loader registered for '{Path.GetExtension(path)}'."))
            .LoadAsync(path, cancellationToken);

    /// <summary>Loads every supported file in a directory (files without a loader are skipped).</summary>
    public async Task<IReadOnlyList<Document>> LoadDirectoryAsync(string directory, bool recursive = true, CancellationToken cancellationToken = default)
    {
        var docs = new List<Document>();
        var files = Directory.GetFiles(directory, "*", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly);
        Array.Sort(files, StringComparer.Ordinal);
        foreach (var file in files)
        {
            var loader = Find(file);
            if (loader is null) continue;
            docs.AddRange(await loader.LoadAsync(file, cancellationToken).ConfigureAwait(false));
        }
        return docs;
    }
}
