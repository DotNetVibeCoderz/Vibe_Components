namespace CivilEngineering.AI.Rag;

/// <summary>Retrieves chunks relevant to a query.</summary>
public interface IRetriever
{
    /// <summary>Returns up to <paramref name="topK"/> hits, best first.</summary>
    Task<IReadOnlyList<RetrievalHit>> RetrieveAsync(string query, int topK = 5, CancellationToken cancellationToken = default);
}

/// <summary>Offline lexical retriever over a <see cref="Bm25Index"/>.</summary>
/// <param name="index">The index.</param>
public sealed class Bm25Retriever(Bm25Index index) : IRetriever
{
    /// <summary>The underlying index.</summary>
    public Bm25Index Index { get; } = index ?? throw new ArgumentNullException(nameof(index));

    /// <inheritdoc />
    public Task<IReadOnlyList<RetrievalHit>> RetrieveAsync(string query, int topK = 5, CancellationToken cancellationToken = default) =>
        Task.FromResult(Index.Search(query, topK));
}

/// <summary>Dense retriever: embeds the query and searches an <see cref="InMemoryVectorStore"/>.</summary>
/// <param name="embeddings">Embedding client.</param>
/// <param name="store">Vector store.</param>
public sealed class VectorRetriever(IEmbeddingClient embeddings, InMemoryVectorStore store) : IRetriever
{
    /// <summary>The store.</summary>
    public InMemoryVectorStore Store { get; } = store ?? throw new ArgumentNullException(nameof(store));

    /// <summary>The embedding client.</summary>
    public IEmbeddingClient Embeddings { get; } = embeddings ?? throw new ArgumentNullException(nameof(embeddings));

    /// <summary>Embeds and stores chunks.</summary>
    public async Task IndexAsync(IReadOnlyList<DocumentChunk> chunks, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        if (chunks.Count == 0) return;
        var texts = new string[chunks.Count];
        for (var i = 0; i < texts.Length; i++) texts[i] = chunks[i].IndexText;
        var vectors = await Embeddings.EmbedAsync(texts, cancellationToken).ConfigureAwait(false);
        for (var i = 0; i < chunks.Count; i++) Store.Add(chunks[i], vectors[i]);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RetrievalHit>> RetrieveAsync(string query, int topK = 5, CancellationToken cancellationToken = default)
    {
        if (Store.Count == 0) return [];
        var q = await Embeddings.EmbedAsync([query], cancellationToken).ConfigureAwait(false);
        return Store.Search(q[0], topK);
    }
}

/// <summary>
/// Hybrid retriever fusing several retrievers with Reciprocal Rank Fusion
/// (Cormack, Clarke &amp; Büttcher, "Reciprocal Rank Fusion outperforms Condorcet and individual rank learning methods", SIGIR 2009):
/// <c>score(d) = Σ 1 / (k + rank_i(d))</c> with ranks starting at 1.
/// </summary>
public sealed class HybridRetriever : IRetriever
{
    private readonly IRetriever[] _retrievers;

    /// <summary>Creates the retriever.</summary>
    /// <param name="retrievers">Retrievers to fuse (e.g. BM25 and vector).</param>
    public HybridRetriever(params IRetriever[] retrievers)
    {
        ArgumentNullException.ThrowIfNull(retrievers);
        if (retrievers.Length == 0) throw new ArgumentException("At least one retriever is required.", nameof(retrievers));
        _retrievers = retrievers;
    }

    /// <summary>RRF constant k (60 in the original paper).</summary>
    public int RrfK { get; init; } = 60;

    /// <summary>How many candidates to pull from each retriever per requested result.</summary>
    public int CandidateMultiplier { get; init; } = 3;

    /// <inheritdoc />
    public async Task<IReadOnlyList<RetrievalHit>> RetrieveAsync(string query, int topK = 5, CancellationToken cancellationToken = default)
    {
        var tasks = new Task<IReadOnlyList<RetrievalHit>>[_retrievers.Length];
        for (var i = 0; i < tasks.Length; i++) tasks[i] = _retrievers[i].RetrieveAsync(query, topK * CandidateMultiplier, cancellationToken);
        var lists = await Task.WhenAll(tasks).ConfigureAwait(false);
        return ReciprocalRankFusion(lists, topK, RrfK);
    }

    /// <summary>Fuses ranked lists by chunk id using RRF.</summary>
    public static IReadOnlyList<RetrievalHit> ReciprocalRankFusion(IReadOnlyList<IReadOnlyList<RetrievalHit>> rankedLists, int topK, int k = 60)
    {
        ArgumentNullException.ThrowIfNull(rankedLists);
        var fused = new Dictionary<string, (DocumentChunk Chunk, double Score, int FirstSeen)>(StringComparer.Ordinal);
        var order = 0;
        foreach (var list in rankedLists)
        {
            for (var rank = 0; rank < list.Count; rank++)
            {
                var hit = list[rank];
                var add = 1.0 / (k + rank + 1);
                fused[hit.Chunk.Id] = fused.TryGetValue(hit.Chunk.Id, out var e)
                    ? (e.Chunk, e.Score + add, e.FirstSeen)
                    : (hit.Chunk, add, order++);
            }
        }
        var all = new List<(DocumentChunk Chunk, double Score, int FirstSeen)>(fused.Values);
        all.Sort((a, b) => b.Score != a.Score ? b.Score.CompareTo(a.Score) : a.FirstSeen.CompareTo(b.FirstSeen));
        var n = Math.Min(topK, all.Count);
        var result = new RetrievalHit[n];
        for (var i = 0; i < n; i++) result[i] = new RetrievalHit(all[i].Chunk, all[i].Score);
        return result;
    }
}
