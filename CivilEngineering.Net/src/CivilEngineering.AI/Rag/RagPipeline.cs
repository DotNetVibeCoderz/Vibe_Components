using System.Text;
using CivilEngineering.AI.Chat;

namespace CivilEngineering.AI.Rag;

/// <summary>A numbered source used to answer a question.</summary>
/// <param name="Number">Citation number as it appears in the answer (<c>[1]</c>).</param>
/// <param name="Chunk">The retrieved chunk.</param>
/// <param name="Score">Retrieval score.</param>
public sealed record RagSource(int Number, DocumentChunk Chunk, double Score)
{
    /// <summary>Citation line: <c>[1] Title › Heading (source)</c>.</summary>
    public override string ToString() =>
        Chunk.Source is { Length: > 0 } s ? $"[{Number}] {Chunk.Citation} ({s})" : $"[{Number}] {Chunk.Citation}";
}

/// <summary>Answer produced by <see cref="RagPipeline.AskAsync"/>.</summary>
/// <param name="Question">The question.</param>
/// <param name="Answer">Answer text with inline <c>[n]</c> citations.</param>
/// <param name="Sources">Numbered sources that were placed in the context.</param>
/// <param name="UsedLlm">False when the answer was produced offline (extractive, BM25 only).</param>
/// <param name="Usage">LLM token usage (zero offline).</param>
public sealed record RagAnswer(string Question, string Answer, IReadOnlyList<RagSource> Sources, bool UsedLlm, ChatUsage Usage)
{
    /// <summary>Citation numbers that actually appear in <see cref="Answer"/>, ascending and distinct.</summary>
    public IReadOnlyList<int> CitedNumbers
    {
        get
        {
            var set = new SortedSet<int>();
            var a = Answer;
            for (var i = 0; i < a.Length; i++)
            {
                if (a[i] != '[') continue;
                var j = i + 1;
                var n = 0;
                while (j < a.Length && char.IsAsciiDigit(a[j]) && j - i < 4) n = n * 10 + (a[j++] - '0');
                if (j > i + 1 && j < a.Length && a[j] == ']' && n >= 1 && n <= Sources.Count) set.Add(n);
            }
            return [.. set];
        }
    }

    /// <summary>Answer followed by a "Sources" list.</summary>
    public string ToMarkdown()
    {
        var sb = new StringBuilder(Answer.TrimEnd());
        if (Sources.Count > 0)
        {
            sb.Append("\n\nSources:\n");
            foreach (var s in Sources) sb.Append("- ").Append(s).Append('\n');
        }
        return sb.ToString();
    }
}

/// <summary>Options for <see cref="RagPipeline"/>.</summary>
public sealed record RagOptions
{
    /// <summary>Chunks placed in the context.</summary>
    public int TopK { get; init; } = 5;

    /// <summary>Upper bound on context characters.</summary>
    public int MaxContextChars { get; init; } = 12000;

    /// <summary>Chunking parameters.</summary>
    public ChunkingOptions Chunking { get; init; } = ChunkingOptions.Default;

    /// <summary>System prompt for the LLM path; null uses <see cref="RagPipeline.DefaultSystemPrompt"/>.</summary>
    public string? SystemPrompt { get; init; }

    /// <summary>Chat options for the LLM call.</summary>
    public ChatOptions? ChatOptions { get; init; }

    /// <summary>Sentences in an offline extractive answer.</summary>
    public int ExtractiveSentences { get; init; } = 4;
}

/// <summary>
/// Retrieval-augmented generation over BIM and engineering documents: load → chunk → index (BM25, plus vectors when an
/// <see cref="IEmbeddingClient"/> is supplied, fused with RRF) → retrieve → answer with numbered citations.
/// Without an <see cref="ILlmClient"/> it answers offline by extracting the best-matching sentences, so the whole
/// pipeline works with no API key.
/// </summary>
/// <example>
/// <code>
/// var rag = new RagPipeline();                       // offline BM25
/// await rag.AddDirectoryAsync("docs/specs");
/// var answer = await rag.AskAsync("What concrete cover is required for footings?");
/// Console.WriteLine(answer.ToMarkdown());
/// </code>
/// </example>
public sealed class RagPipeline
{
    /// <summary>Default system prompt for the LLM path.</summary>
    public const string DefaultSystemPrompt =
        "You are a civil engineering assistant answering questions about BIM models, specifications and engineering documents. " +
        "Answer only from the numbered sources in the context. Cite every claim inline with its source number, e.g. [1] or [2][3]. " +
        "Keep units as given in the sources. If the sources do not contain the answer, say that the indexed documents do not cover it.";

    private readonly Bm25Index _bm25 = new();
    private readonly List<DocumentChunk> _pendingEmbedding = [];
    private readonly SemaphoreSlim _embedGate = new(1, 1);
    private readonly object _gate = new();
    private readonly IRetriever _retriever;
    private readonly VectorRetriever? _vector;
    private int _documents;

    /// <summary>Creates the pipeline.</summary>
    /// <param name="llm">Chat client for generated answers; null for offline extractive answers.</param>
    /// <param name="embeddings">Embedding client for hybrid retrieval; null for BM25 only.</param>
    /// <param name="options">Options.</param>
    public RagPipeline(ILlmClient? llm = null, IEmbeddingClient? embeddings = null, RagOptions? options = null)
    {
        Llm = llm;
        Options = options ?? new RagOptions();
        var lexical = new Bm25Retriever(_bm25);
        if (embeddings is not null)
        {
            _vector = new VectorRetriever(embeddings, new InMemoryVectorStore());
            _retriever = new HybridRetriever(lexical, _vector);
        }
        else
        {
            _retriever = lexical;
        }
    }

    /// <summary>The chat client, or null when offline.</summary>
    public ILlmClient? Llm { get; }

    /// <summary>Options.</summary>
    public RagOptions Options { get; }

    /// <summary>Loader registry; register extra loaders here (e.g. an IFC summary loader from the BIM module).</summary>
    public DocumentLoaderRegistry Loaders { get; } = new();

    /// <summary>The lexical index.</summary>
    public Bm25Index LexicalIndex => _bm25;

    /// <summary>The vector store, when embeddings are enabled.</summary>
    public InMemoryVectorStore? VectorStore => _vector?.Store;

    /// <summary>Number of documents added.</summary>
    public int DocumentCount => _documents;

    /// <summary>Number of chunks indexed.</summary>
    public int ChunkCount { get { lock (_gate) return _bm25.Count; } }

    /// <summary>Chunks and indexes a document. Embeddings (if enabled) are computed lazily on the next retrieval.</summary>
    public IReadOnlyList<DocumentChunk> AddDocument(Document document)
    {
        var chunks = TextChunker.Chunk(document, Options.Chunking);
        lock (_gate)
        {
            _bm25.AddRange(chunks);
            if (_vector is not null) _pendingEmbedding.AddRange(chunks);
            _documents++;
        }
        return chunks;
    }

    /// <summary>Adds raw text as a document.</summary>
    public IReadOnlyList<DocumentChunk> AddText(string title, string text, string? source = null, string? id = null) =>
        AddDocument(new Document(id ?? source ?? $"doc-{_documents + 1}", title, text, source));

    /// <summary>Loads and adds one file; returns the number of chunks added.</summary>
    public async Task<int> AddFileAsync(string path, CancellationToken cancellationToken = default)
    {
        var docs = await Loaders.LoadFileAsync(path, cancellationToken).ConfigureAwait(false);
        var n = 0;
        foreach (var d in docs) n += AddDocument(d).Count;
        return n;
    }

    /// <summary>Loads and adds every supported file in a directory; returns the number of chunks added.</summary>
    public async Task<int> AddDirectoryAsync(string directory, bool recursive = true, CancellationToken cancellationToken = default)
    {
        var docs = await Loaders.LoadDirectoryAsync(directory, recursive, cancellationToken).ConfigureAwait(false);
        var n = 0;
        foreach (var d in docs) n += AddDocument(d).Count;
        return n;
    }

    /// <summary>Retrieves the most relevant chunks (hybrid when embeddings are enabled).</summary>
    public async Task<IReadOnlyList<RetrievalHit>> RetrieveAsync(string query, int? topK = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        await EnsureEmbeddedAsync(cancellationToken).ConfigureAwait(false);
        return await _retriever.RetrieveAsync(query, topK ?? Options.TopK, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Builds the numbered context block placed in the prompt.</summary>
    public static (string Context, IReadOnlyList<RagSource> Sources) BuildContext(IReadOnlyList<RetrievalHit> hits, int maxChars = 12000)
    {
        ArgumentNullException.ThrowIfNull(hits);
        var sb = new StringBuilder();
        var sources = new List<RagSource>(hits.Count);
        foreach (var hit in hits)
        {
            var number = sources.Count + 1;
            var header = $"[{number}] {hit.Chunk.Citation}" + (hit.Chunk.Source is { Length: > 0 } s ? $" ({s})" : string.Empty);
            var remaining = maxChars - sb.Length - header.Length - 4;
            if (remaining < 80 && sources.Count > 0) break;
            var body = hit.Chunk.Text.Length > remaining ? hit.Chunk.Text[..Math.Max(0, remaining)] + "…" : hit.Chunk.Text;
            sb.Append(header).Append('\n').Append(body).Append("\n\n");
            sources.Add(new RagSource(number, hit.Chunk, hit.Score));
        }
        return (sb.ToString().TrimEnd(), sources);
    }

    /// <summary>Answers a question with numbered citations, via the LLM when configured, otherwise offline.</summary>
    public async Task<RagAnswer> AskAsync(string question, CancellationToken cancellationToken = default)
    {
        var hits = await RetrieveAsync(question, Options.TopK, cancellationToken).ConfigureAwait(false);
        var (context, sources) = BuildContext(hits, Options.MaxContextChars);
        if (sources.Count == 0)
            return new RagAnswer(question, "The indexed documents do not contain information relevant to this question.", [], false, default);

        if (Llm is null)
            return new RagAnswer(question, ExtractiveAnswer(question, sources), sources, false, default);

        var messages = new[]
        {
            ChatMessage.System(Options.SystemPrompt ?? DefaultSystemPrompt),
            ChatMessage.User($"Context:\n{context}\n\nQuestion: {question}"),
        };
        var response = await Llm.CompleteAsync(messages, Options.ChatOptions, cancellationToken).ConfigureAwait(false);
        return new RagAnswer(question, response.Text, sources, true, response.Usage);
    }

    private async Task EnsureEmbeddedAsync(CancellationToken cancellationToken)
    {
        if (_vector is null) return;
        await _embedGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocumentChunk[] pending;
            lock (_gate)
            {
                if (_pendingEmbedding.Count == 0) return;
                pending = [.. _pendingEmbedding];
                _pendingEmbedding.Clear();
            }
            try
            {
                await _vector.IndexAsync(pending, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                lock (_gate) _pendingEmbedding.InsertRange(0, pending);
                throw;
            }
        }
        finally
        {
            _embedGate.Release();
        }
    }

    /// <summary>Offline answer: the sentences that best cover the query terms (IDF weighted), each with its citation.</summary>
    private string ExtractiveAnswer(string question, IReadOnlyList<RagSource> sources)
    {
        var queryTerms = new HashSet<string>(TextTokenizer.Tokenize(question), StringComparer.Ordinal);
        var candidates = new List<(string Sentence, int Source, double Score, int Order)>();
        var order = 0;
        foreach (var src in sources)
        {
            foreach (var sentence in SplitSentences(src.Chunk.Text))
            {
                var terms = TextTokenizer.Tokenize(sentence);
                if (terms.Count == 0) continue;
                double score = 0;
                var matched = new HashSet<string>(StringComparer.Ordinal);
                foreach (var t in terms)
                    if (queryTerms.Contains(t) && matched.Add(t)) score += _bm25.Idf(t);
                if (score <= 0) continue;
                // Mild preference for higher-ranked sources and concise sentences.
                score *= 1.0 / (1 + 0.15 * (src.Number - 1));
                score /= Math.Sqrt(Math.Max(8, terms.Count) / 8.0);
                candidates.Add((sentence, src.Number, score, order++));
            }
        }
        if (candidates.Count == 0)
        {
            var first = sources[0];
            return $"The most relevant passage is from {first.Chunk.Citation} [{first.Number}]:\n{TextChunker.Tail(first.Chunk.Text, 400)}";
        }
        candidates.Sort((a, b) => b.Score != a.Score ? b.Score.CompareTo(a.Score) : a.Order.CompareTo(b.Order));
        var take = Math.Min(Math.Max(1, Options.ExtractiveSentences), candidates.Count);
        var chosen = candidates.GetRange(0, take);
        chosen.Sort((a, b) => a.Order.CompareTo(b.Order)); // keep document order for readability
        var sb = new StringBuilder("From the indexed documents:\n");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in chosen)
        {
            if (!seen.Add(c.Sentence)) continue;
            sb.Append("- ").Append(c.Sentence).Append(" [").Append(c.Source).Append("]\n");
        }
        return sb.ToString().TrimEnd();
    }

    private static string? CleanSentence(string text, int start, int length)
    {
        var s = text.AsSpan(start, length).Trim().TrimStart("#-*> ".AsSpan()).Trim();
        return s.Length >= 3 ? s.ToString() : null;
    }

    internal static IEnumerable<string> SplitSentences(string text)
    {
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            var end = i == text.Length;
            var boundary = end || text[i] == '\n'
                || (text[i] is '.' or '!' or '?' && i + 1 < text.Length && char.IsWhiteSpace(text[i + 1]) && !(i > 0 && char.IsDigit(text[i - 1]) && i + 1 < text.Length && char.IsDigit(text[i + 1])));
            if (!boundary) continue;
            var len = (end || text[i] == '\n' ? i : i + 1) - start;
            if (len > 0)
            {
                var s = CleanSentence(text, start, len);
                if (s is not null) yield return s;
            }
            start = i + 1;
        }
    }
}
