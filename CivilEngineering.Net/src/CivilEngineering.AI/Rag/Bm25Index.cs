namespace CivilEngineering.AI.Rag;

/// <summary>
/// Lexical tokenizer for BM25: lower-cases, splits on non letter/digit characters (keeping decimals such as <c>0.85</c>
/// and identifiers such as <c>C30</c>), and removes common English and Indonesian stop words.
/// </summary>
public static class TextTokenizer
{
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        // English
        "a", "an", "and", "are", "as", "at", "be", "by", "for", "from", "has", "have", "how", "in", "is", "it", "its",
        "of", "on", "or", "that", "the", "this", "to", "was", "were", "what", "when", "where", "which", "who", "why",
        "with", "will", "shall", "should", "can", "do", "does", "not", "but", "if", "than", "then", "there", "these",
        "those", "into", "about", "per", "we", "our", "you", "your", "they", "their", "i", "me", "my",
        // Bahasa Indonesia
        "dan", "yang", "di", "ke", "dari", "untuk", "pada", "dengan", "adalah", "ini", "itu", "atau", "dalam", "akan",
        "oleh", "sebagai", "juga", "tidak", "bisa", "dapat", "harus", "apa", "bagaimana", "berapa", "kami", "kita",
    };

    /// <summary>Tokenizes <paramref name="text"/> into normalised terms.</summary>
    public static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        if (string.IsNullOrEmpty(text)) return tokens;
        Span<char> buffer = stackalloc char[64];
        var len = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            var c = i < text.Length ? text[i] : ' ';
            var keep = char.IsLetterOrDigit(c)
                || (c is '.' or ',' && len > 0 && char.IsDigit(buffer[len - 1]) && i + 1 < text.Length && char.IsDigit(text[i + 1]));
            if (keep)
            {
                if (len < buffer.Length) buffer[len++] = c == ',' ? '.' : char.ToLowerInvariant(c);
                continue;
            }
            if (len > 0)
            {
                var token = new string(buffer[..len]);
                if (!StopWords.Contains(token) && (len > 1 || char.IsDigit(token[0]))) tokens.Add(token);
                len = 0;
            }
        }
        return tokens;
    }
}

/// <summary>A retrieved chunk with its score.</summary>
/// <param name="Chunk">The chunk.</param>
/// <param name="Score">Retriever-specific score (BM25, cosine, or RRF).</param>
public sealed record RetrievalHit(DocumentChunk Chunk, double Score);

/// <summary>
/// Okapi BM25 inverted index (Robertson &amp; Zaragoza, "The Probabilistic Relevance Framework: BM25 and Beyond", 2009),
/// with the non-negative IDF <c>ln(1 + (N − df + 0.5)/(df + 0.5))</c>. Fully offline; no model needed.
/// </summary>
public sealed class Bm25Index
{
    private readonly Dictionary<string, List<(int Doc, int Tf)>> _postings = new(StringComparer.Ordinal);
    private readonly List<DocumentChunk> _chunks = [];
    private readonly List<int> _lengths = [];
    private long _totalLength;

    /// <summary>Creates an index with the usual parameters.</summary>
    /// <param name="k1">Term-frequency saturation (1.2–2.0).</param>
    /// <param name="b">Length normalisation (0–1).</param>
    public Bm25Index(double k1 = 1.2, double b = 0.75)
    {
        K1 = k1;
        B = b;
    }

    /// <summary>Term-frequency saturation.</summary>
    public double K1 { get; }

    /// <summary>Length normalisation.</summary>
    public double B { get; }

    /// <summary>Number of indexed chunks.</summary>
    public int Count => _chunks.Count;

    /// <summary>Number of distinct terms.</summary>
    public int VocabularySize => _postings.Count;

    /// <summary>Indexed chunks in insertion order.</summary>
    public IReadOnlyList<DocumentChunk> Chunks => _chunks;

    /// <summary>Adds a chunk.</summary>
    public void Add(DocumentChunk chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        var doc = _chunks.Count;
        _chunks.Add(chunk);
        var tokens = TextTokenizer.Tokenize(chunk.IndexText);
        _lengths.Add(tokens.Count);
        _totalLength += tokens.Count;
        var tf = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var t in tokens) tf[t] = tf.TryGetValue(t, out var n) ? n + 1 : 1;
        foreach (var (term, count) in tf)
        {
            if (!_postings.TryGetValue(term, out var list)) _postings[term] = list = [];
            list.Add((doc, count));
        }
    }

    /// <summary>Adds several chunks.</summary>
    public void AddRange(IEnumerable<DocumentChunk> chunks)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        foreach (var c in chunks) Add(c);
    }

    /// <summary>Inverse document frequency of <paramref name="term"/> (already normalised).</summary>
    public double Idf(string term)
    {
        var df = _postings.TryGetValue(term, out var list) ? list.Count : 0;
        var n = _chunks.Count;
        return Math.Log(1 + (n - df + 0.5) / (df + 0.5));
    }

    /// <summary>Returns the top <paramref name="topK"/> chunks for <paramref name="query"/>, best first. Chunks with score 0 are omitted.</summary>
    public IReadOnlyList<RetrievalHit> Search(string query, int topK = 5)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(topK, 1);
        var n = _chunks.Count;
        if (n == 0) return [];
        var avgdl = Math.Max(1.0, (double)_totalLength / n);
        var scores = new double[n];
        var terms = TextTokenizer.Tokenize(query);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var term in terms)
        {
            if (!seen.Add(term) || !_postings.TryGetValue(term, out var postings)) continue;
            var idf = Math.Log(1 + (n - postings.Count + 0.5) / (postings.Count + 0.5));
            foreach (var (doc, tf) in postings)
            {
                var norm = K1 * (1 - B + B * _lengths[doc] / avgdl);
                scores[doc] += idf * (tf * (K1 + 1)) / (tf + norm);
            }
        }
        return TopK(scores, topK, _chunks);
    }

    internal static IReadOnlyList<RetrievalHit> TopK(double[] scores, int k, IReadOnlyList<DocumentChunk> chunks)
    {
        // Min-heap of size k: O(n log k).
        var heap = new PriorityQueue<int, (double Score, int NegIndex)>(k + 1);
        for (var i = 0; i < scores.Length; i++)
        {
            var s = scores[i];
            if (s <= 0 || double.IsNaN(s)) continue;
            heap.Enqueue(i, (s, -i));
            if (heap.Count > k) heap.Dequeue();
        }
        var result = new RetrievalHit[heap.Count];
        for (var j = result.Length - 1; j >= 0; j--)
        {
            var idx = heap.Dequeue();
            result[j] = new RetrievalHit(chunks[idx], scores[idx]);
        }
        return result;
    }
}
