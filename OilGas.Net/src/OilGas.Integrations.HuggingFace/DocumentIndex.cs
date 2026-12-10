using System.Buffers;
using System.Text;
using System.Text.Json;
using OilGas.AI.Llm;

namespace OilGas.Integrations.HuggingFace;

/// <summary>A searchable chunk of a document.</summary>
/// <param name="Source">Source path or name.</param>
/// <param name="Heading">Heading path (e.g. "Reservoir › Simulation").</param>
/// <param name="Text">Chunk text.</param>
public sealed record DocChunk(string Source, string Heading, string Text);

/// <summary>A search result.</summary>
public sealed record SearchHit(DocChunk Chunk, double Score);

/// <summary>
/// In-memory vector index over markdown documents: documents are split by headings (and into windows of at most
/// <see cref="MaxChunkChars"/> characters), embedded with an <see cref="ITextEmbedder"/>, and searched by cosine similarity.
/// Thread-safe for concurrent searches after indexing.
/// </summary>
public sealed class DocumentIndex
{
    private readonly List<(DocChunk Chunk, float[] Vector)> _items = [];
    private readonly object _gate = new();

    /// <summary>Creates an index.</summary>
    public DocumentIndex(ITextEmbedder embedder, int maxChunkChars = 1200)
    {
        Embedder = embedder ?? throw new ArgumentNullException(nameof(embedder));
        MaxChunkChars = Math.Max(200, maxChunkChars);
    }

    /// <summary>The embedder.</summary>
    public ITextEmbedder Embedder { get; }

    /// <summary>Maximum characters per chunk.</summary>
    public int MaxChunkChars { get; }

    /// <summary>Number of indexed chunks.</summary>
    public int Count { get { lock (_gate) return _items.Count; } }

    /// <summary>Distinct sources indexed.</summary>
    public IReadOnlyList<string> Sources { get { lock (_gate) return _items.Select(i => i.Chunk.Source).Distinct().ToList(); } }

    /// <summary>Splits and indexes a markdown document; returns the number of chunks added.</summary>
    public int AddMarkdown(string source, string markdown)
    {
        var chunks = Chunk(source, markdown ?? "", MaxChunkChars);
        var vectors = chunks.Select(c => Embedder.Embed(c.Heading + "\n" + c.Text)).ToList();
        lock (_gate) for (int i = 0; i < chunks.Count; i++) _items.Add((chunks[i], vectors[i]));
        return chunks.Count;
    }

    /// <summary>Indexes every markdown file under a directory; returns the number of chunks added.</summary>
    /// <param name="directory">Root folder, e.g. <c>docs/en</c>.</param>
    /// <param name="pattern">File pattern.</param>
    /// <param name="recursive">Search subfolders.</param>
    public int AddDirectory(string directory, string pattern = "*.md", bool recursive = true)
    {
        int n = 0;
        foreach (var file in Directory.EnumerateFiles(directory, pattern, recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly).Order(StringComparer.Ordinal))
            n += AddMarkdown(Path.GetRelativePath(directory, file).Replace('\\', '/'), File.ReadAllText(file));
        return n;
    }

    /// <summary>Returns the <paramref name="topK"/> chunks most similar to the query (cosine similarity, highest first).</summary>
    public IReadOnlyList<SearchHit> Search(string query, int topK = 5)
    {
        if (string.IsNullOrWhiteSpace(query) || topK <= 0) return [];
        var q = Embedder.Embed(query);
        List<(DocChunk Chunk, float[] Vector)> items;
        lock (_gate) items = [.. _items];
        return items.Select(i => new SearchHit(i.Chunk, Cosine(q, i.Vector)))
            .OrderByDescending(h => h.Score).Take(topK).ToList();
    }

    /// <summary>Splits markdown into heading-scoped chunks of at most <paramref name="maxChars"/> characters (code fences kept intact where possible).</summary>
    public static List<DocChunk> Chunk(string source, string markdown, int maxChars = 1200)
    {
        var result = new List<DocChunk>();
        var headings = new List<string>();
        var sb = new StringBuilder();
        bool inFence = false;
        foreach (var raw in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal)) inFence = !inFence;
            if (!inFence && line.StartsWith('#'))
            {
                int level = line.TakeWhile(c => c == '#').Count();
                if (level <= 6 && line.Length > level && line[level] == ' ')
                {
                    Flush();
                    while (headings.Count >= level) headings.RemoveAt(headings.Count - 1);
                    while (headings.Count < level - 1) headings.Add("");
                    headings.Add(line[(level + 1)..].Trim());
                    continue;
                }
            }
            if (sb.Length + line.Length + 1 > maxChars && !inFence) Flush();
            sb.Append(line).Append('\n');
        }
        Flush();
        return result;

        void Flush()
        {
            var text = sb.ToString().Trim();
            sb.Clear();
            if (text.Length == 0) return;
            for (int start = 0; start < text.Length; start += maxChars * 2)
                result.Add(new DocChunk(source, string.Join(" › ", headings.Where(h => h.Length > 0)), text.Substring(start, Math.Min(maxChars * 2, text.Length - start))));
        }
    }

    private static double Cosine(float[] a, float[] b)
    {
        int n = Math.Min(a.Length, b.Length);
        double dot = 0, na = 0, nb = 0;
        for (int i = 0; i < n; i++) { dot += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
        return na == 0 || nb == 0 ? 0 : dot / Math.Sqrt(na * nb);
    }
}

/// <summary>
/// Registers the <c>search_engineering_docs</c> tool into an OilGas.AI <see cref="ToolRegistry"/> so the LLM copilot can
/// retrieve relevant passages from the OilGas engineering documentation (RAG).
/// Arguments: <c>{"query": string, "top_k": int (1..10, default 4)}</c>. Result: <c>{"query", "results":[{"source","heading","score","text"}]}</c>.
/// </summary>
public static class EngineeringDocsTool
{
    /// <summary>Default tool name.</summary>
    public const string ToolName = "search_engineering_docs";

    private const string Schema = """
        {"type":"object","properties":{"query":{"type":"string","description":"Natural-language question or keywords, e.g. 'how is OOIP captured before a simulation run'"},"top_k":{"type":"integer","minimum":1,"maximum":10,"description":"Number of passages to return (default 4)"}},"required":["query"]}
        """;

    /// <summary>Creates the tool over an index.</summary>
    public static CopilotTool Create(DocumentIndex index, string name = ToolName, int maxTextChars = 1500)
    {
        ArgumentNullException.ThrowIfNull(index);
        return new CopilotTool(name,
            "Searches the OilGas.Net engineering documentation (modules, tutorials, architecture) and returns the most relevant passages with their source file. Use it to ground answers about library APIs, units and workflows.",
            Schema, args => Handle(index, args, maxTextChars));
    }

    /// <summary>Registers the tool into a registry and returns the registry.</summary>
    public static ToolRegistry Register(ToolRegistry registry, DocumentIndex index, string name = ToolName)
    {
        ArgumentNullException.ThrowIfNull(registry);
        return registry.Register(Create(index, name));
    }

    /// <summary>
    /// Builds an index over a docs folder and registers the tool. Uses <paramref name="embedder"/> when given, otherwise
    /// the offline <see cref="HashingEmbedder"/>.
    /// </summary>
    public static DocumentIndex RegisterDocs(ToolRegistry registry, string docsDirectory, ITextEmbedder? embedder = null)
    {
        var index = new DocumentIndex(embedder ?? new HashingEmbedder());
        index.AddDirectory(docsDirectory);
        Register(registry, index);
        return index;
    }

    /// <summary>
    /// Walks up from <paramref name="start"/> (default: the app base directory) looking for an OilGas.Net <c>docs/en</c>
    /// folder; returns null when not found.
    /// </summary>
    public static string? FindDocsDirectory(string? start = null, string language = "en")
    {
        for (var dir = new DirectoryInfo(start ?? AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "docs", language);
            if (Directory.Exists(Path.Combine(candidate, "modules"))) return candidate;
        }
        return null;
    }

    private static string Handle(DocumentIndex index, JsonElement args, int maxTextChars)
    {
        string query = args.TryGetProperty("query", out var q) && q.ValueKind == JsonValueKind.String ? q.GetString() ?? "" : "";
        int topK = args.TryGetProperty("top_k", out var k) && k.ValueKind == JsonValueKind.Number && k.TryGetInt32(out var kk) ? Math.Clamp(kk, 1, 10) : 4;
        var buf = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buf))
        {
            w.WriteStartObject();
            if (string.IsNullOrWhiteSpace(query)) w.WriteString("error", "Argument 'query' is required.");
            else
            {
                w.WriteString("query", query);
                w.WriteStartArray("results");
                foreach (var hit in index.Search(query, topK))
                {
                    w.WriteStartObject();
                    w.WriteString("source", hit.Chunk.Source);
                    w.WriteString("heading", hit.Chunk.Heading);
                    w.WriteNumber("score", Math.Round(hit.Score, 4));
                    w.WriteString("text", hit.Chunk.Text.Length > maxTextChars ? hit.Chunk.Text[..maxTextChars] + "…" : hit.Chunk.Text);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buf.WrittenSpan);
    }
}
