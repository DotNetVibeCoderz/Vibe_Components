using System.Text;

namespace CivilEngineering.AI.Rag;

/// <summary>A retrievable piece of a <see cref="Document"/>.</summary>
/// <param name="Id">Chunk id: <c>{documentId}#{index}</c>.</param>
/// <param name="DocumentId">Owning document id.</param>
/// <param name="DocumentTitle">Owning document title.</param>
/// <param name="Source">Owning document source path/URL.</param>
/// <param name="Heading">Markdown heading path (<c>"Design &gt; Loads"</c>) or null.</param>
/// <param name="Text">Chunk text (may begin with overlap from the previous chunk).</param>
/// <param name="Index">Zero-based chunk index within the document.</param>
/// <param name="StartOffset">Character offset of the chunk's first new paragraph in the document text.</param>
public sealed record DocumentChunk(string Id, string DocumentId, string DocumentTitle, string? Source, string? Heading, string Text, int Index, int StartOffset)
{
    /// <summary>Text used for lexical indexing (heading plus body).</summary>
    public string IndexText => Heading is null ? Text : Heading + "\n" + Text;

    /// <summary>Short citation label: <c>Title › Heading</c>.</summary>
    public string Citation => Heading is null ? DocumentTitle : $"{DocumentTitle} › {Heading}";
}

/// <summary>Chunking parameters.</summary>
/// <param name="MaxChars">Target maximum chunk length in characters (about 4 characters per token for English).</param>
/// <param name="OverlapChars">Characters of the previous chunk repeated at the start of the next one in the same section.</param>
/// <param name="SplitOnHeadings">Never let a chunk span two Markdown sections.</param>
public sealed record ChunkingOptions(int MaxChars = 1200, int OverlapChars = 150, bool SplitOnHeadings = true)
{
    /// <summary>Default options.</summary>
    public static ChunkingOptions Default { get; } = new();
}

/// <summary>
/// Splits documents by Markdown headings, then by paragraphs, packing paragraphs up to <see cref="ChunkingOptions.MaxChars"/>
/// with word-boundary overlap. Oversized paragraphs are split at sentence ends, then at word boundaries.
/// </summary>
public static class TextChunker
{
    /// <summary>Chunks a document.</summary>
    public static IReadOnlyList<DocumentChunk> Chunk(Document document, ChunkingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        options ??= ChunkingOptions.Default;
        if (options.MaxChars < 50) throw new ArgumentOutOfRangeException(nameof(options), "MaxChars must be at least 50.");
        var overlap = Math.Clamp(options.OverlapChars, 0, options.MaxChars / 2);

        var chunks = new List<DocumentChunk>();
        var headings = new string?[7];
        string? currentHeading = null;
        var paragraphs = new List<(string Text, int Offset)>();
        var para = new StringBuilder();
        var paraStart = -1;
        var text = document.Text.Replace("\r\n", "\n", StringComparison.Ordinal);

        void FlushParagraph()
        {
            if (para.Length > 0)
            {
                var p = para.ToString().Trim();
                if (p.Length > 0) paragraphs.Add((p, paraStart));
            }
            para.Clear();
            paraStart = -1;
        }

        void FlushSection()
        {
            FlushParagraph();
            Pack(document, paragraphs, currentHeading, options.MaxChars, overlap, chunks);
            paragraphs.Clear();
        }

        var pos = 0;
        while (pos <= text.Length)
        {
            var nl = text.IndexOf('\n', pos);
            var end = nl < 0 ? text.Length : nl;
            var line = text.AsSpan(pos, end - pos);
            var trimmed = line.TrimStart();
            var level = HeadingLevel(trimmed);
            if (level > 0)
            {
                if (options.SplitOnHeadings) FlushSection(); else FlushParagraph();
                headings[level] = trimmed[(level + 1)..].Trim().ToString();
                for (var l = level + 1; l < headings.Length; l++) headings[l] = null;
                currentHeading = JoinHeadings(headings);
            }
            else if (line.IsWhiteSpace())
            {
                FlushParagraph();
            }
            else
            {
                if (paraStart < 0) paraStart = pos;
                else para.Append('\n');
                para.Append(line);
            }
            if (nl < 0) break;
            pos = nl + 1;
        }
        FlushSection();
        return chunks;
    }

    /// <summary>Chunks several documents.</summary>
    public static IReadOnlyList<DocumentChunk> Chunk(IEnumerable<Document> documents, ChunkingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(documents);
        var all = new List<DocumentChunk>();
        foreach (var d in documents) all.AddRange(Chunk(d, options));
        return all;
    }

    private static int HeadingLevel(ReadOnlySpan<char> line)
    {
        var level = 0;
        while (level < line.Length && line[level] == '#') level++;
        return level is >= 1 and <= 6 && level < line.Length && line[level] == ' ' ? level : 0;
    }

    private static string? JoinHeadings(string?[] headings)
    {
        var sb = new StringBuilder();
        for (var i = 1; i < headings.Length; i++)
        {
            if (headings[i] is not { Length: > 0 } h) continue;
            if (sb.Length > 0) sb.Append(" > ");
            sb.Append(h);
        }
        return sb.Length > 0 ? sb.ToString() : null;
    }

    private static void Pack(Document doc, List<(string Text, int Offset)> paragraphs, string? heading, int maxChars, int overlap, List<DocumentChunk> chunks)
    {
        // Expand oversized paragraphs into pieces that fit.
        var pieces = new List<(string Text, int Offset)>(paragraphs.Count);
        foreach (var p in paragraphs)
        {
            if (p.Text.Length <= maxChars) pieces.Add(p);
            else foreach (var s in SplitLong(p.Text, maxChars - overlap)) pieces.Add((s, p.Offset));
        }

        var current = new StringBuilder();
        var start = -1;
        string? previous = null;
        foreach (var (pieceText, offset) in pieces)
        {
            if (current.Length > 0 && current.Length + 2 + pieceText.Length > maxChars)
            {
                previous = Emit(doc, heading, current, start, chunks);
                start = -1;
            }
            if (current.Length == 0)
            {
                start = offset;
                if (previous is not null && overlap > 0)
                {
                    var tail = Tail(previous, overlap);
                    if (tail.Length > 0 && tail.Length + 2 + pieceText.Length <= maxChars) current.Append(tail).Append("\n\n");
                }
            }
            else
            {
                current.Append("\n\n");
            }
            current.Append(pieceText);
        }
        if (current.Length > 0) Emit(doc, heading, current, start, chunks);
    }

    private static string Emit(Document doc, string? heading, StringBuilder current, int start, List<DocumentChunk> chunks)
    {
        var text = current.ToString();
        var index = chunks.Count;
        chunks.Add(new DocumentChunk($"{doc.Id}#{index}", doc.Id, doc.Title, doc.Source, heading, text, index, Math.Max(0, start)));
        current.Clear();
        return text;
    }

    /// <summary>Last ≤ <paramref name="max"/> characters, starting at a word boundary.</summary>
    internal static string Tail(string text, int max)
    {
        if (text.Length <= max) return text;
        var start = text.Length - max;
        var space = text.IndexOf(' ', start);
        return space < 0 || space >= text.Length - 1 ? text[start..] : text[(space + 1)..];
    }

    /// <summary>Splits text into pieces ≤ <paramref name="max"/> at sentence ends, falling back to word boundaries.</summary>
    internal static IEnumerable<string> SplitLong(string text, int max)
    {
        max = Math.Max(20, max);
        var pos = 0;
        while (pos < text.Length)
        {
            if (text.Length - pos <= max)
            {
                yield return text[pos..].Trim();
                yield break;
            }
            var window = text.AsSpan(pos, max);
            var cut = -1;
            for (var i = window.Length - 1; i > max / 3; i--)
            {
                if ((window[i] is '.' or '!' or '?' or '\n') && (i + 1 >= window.Length || char.IsWhiteSpace(window[i + 1])))
                {
                    cut = i + 1;
                    break;
                }
            }
            if (cut < 0)
            {
                var space = window.LastIndexOf(' ');
                cut = space > 0 ? space : max;
            }
            var piece = text.Substring(pos, cut).Trim();
            if (piece.Length > 0) yield return piece;
            pos += cut;
            while (pos < text.Length && char.IsWhiteSpace(text[pos])) pos++;
        }
    }
}
