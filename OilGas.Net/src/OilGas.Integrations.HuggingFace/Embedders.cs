using System.Text;
using Gravicode.HFNet.GraviTransformers;

namespace OilGas.Integrations.HuggingFace;

/// <summary>Turns text into a fixed-length embedding vector.</summary>
public interface ITextEmbedder
{
    /// <summary>Embedder identifier (model id or algorithm name).</summary>
    string Name { get; }

    /// <summary>Embeds a text. Vectors from one embedder must all have the same length.</summary>
    float[] Embed(string text);
}

/// <summary>
/// Embeddings from a Hugging Face encoder (BERT/MiniLM/E5/BGE-style sentence models) through HF.Net GraviTransformers.
/// Load from the Hub (<see cref="Load"/>, downloads and caches the model) or from a local snapshot folder
/// (<see cref="Open"/>, works offline). Vectors are L2-normalised.
/// </summary>
public sealed class GraviTransformersEmbedder : ITextEmbedder, IDisposable
{
    /// <summary>A small, fast sentence-embedding model suitable for document search.</summary>
    public const string DefaultModel = "sentence-transformers/all-MiniLM-L6-v2";

    private readonly TransformerModel _model;
    private readonly object _gate = new();

    /// <summary>Wraps an already loaded model.</summary>
    public GraviTransformersEmbedder(TransformerModel model, int maxLength = 256)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        MaxLength = maxLength;
    }

    /// <summary>Downloads (or reuses the local cache of) a Hub model.</summary>
    public static GraviTransformersEmbedder Load(string repoId = DefaultModel, string revision = "main", int maxLength = 256) =>
        new(TransformerModel.Load(repoId, revision), maxLength);

    /// <summary>Opens a model from a local directory (config.json, tokenizer.json, *.safetensors) - no network.</summary>
    public static GraviTransformersEmbedder Open(string directory, int maxLength = 256) =>
        new(TransformerModel.Open(directory), maxLength);

    /// <inheritdoc />
    public string Name => _model.RepoId;

    /// <summary>Maximum token length per text (longer texts are truncated).</summary>
    public int MaxLength { get; }

    /// <inheritdoc />
    public float[] Embed(string text)
    {
        double[] v;
        lock (_gate) v = _model.Embed(text ?? "", MaxLength).ToArray();
        var f = new float[v.Length];
        double norm = 0;
        foreach (var x in v) norm += x * x;
        norm = norm > 0 ? Math.Sqrt(norm) : 1;
        for (int i = 0; i < v.Length; i++) f[i] = (float)(v[i] / norm);
        return f;
    }

    /// <inheritdoc />
    public void Dispose() => _model.Dispose();
}

/// <summary>
/// Dependency-free lexical embedder (feature hashing of word unigrams and bigrams with sub-linear TF, L2-normalised).
/// Used as an offline fallback when no transformer model is available, and in tests.
/// </summary>
public sealed class HashingEmbedder : ITextEmbedder
{
    /// <summary>Creates a hashing embedder.</summary>
    /// <param name="dimension">Vector length (power of two recommended).</param>
    public HashingEmbedder(int dimension = 1024)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(dimension, 16);
        Dimension = dimension;
    }

    /// <summary>Vector length.</summary>
    public int Dimension { get; }

    /// <inheritdoc />
    public string Name => $"hashing-{Dimension}";

    /// <inheritdoc />
    public float[] Embed(string text)
    {
        var v = new float[Dimension];
        var tokens = Tokenize(text);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < tokens.Count; i++)
        {
            Bump(counts, tokens[i]);
            if (i > 0) Bump(counts, tokens[i - 1] + " " + tokens[i]);
        }
        foreach (var (term, n) in counts)
        {
            uint h = Fnv1a(term);
            float w = 1 + MathF.Log(n);
            v[h % (uint)Dimension] += (h & 0x80000000u) != 0 ? -w : w;
        }
        double norm = 0;
        foreach (var x in v) norm += x * x;
        if (norm > 0) { float inv = (float)(1 / Math.Sqrt(norm)); for (int i = 0; i < v.Length; i++) v[i] *= inv; }
        return v;
    }

    /// <summary>Lower-cases and splits on non-alphanumerics, dropping 1-character tokens and common stop words.</summary>
    public static List<string> Tokenize(string text)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(text)) return result;
        var sb = new StringBuilder();
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
            else Flush();
        }
        Flush();
        return result;

        void Flush()
        {
            if (sb.Length > 1 && !StopWords.Contains(sb.ToString())) result.Add(sb.ToString());
            sb.Clear();
        }
    }

    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "the", "and", "or", "of", "to", "in", "is", "are", "for", "on", "with", "as", "by", "an", "be", "it", "this", "that", "from", "at",
        "yang", "dan", "di", "ke", "dari", "untuk", "dengan", "ini", "itu", "atau", "pada",
    };

    private static void Bump(Dictionary<string, int> d, string k) => d[k] = d.TryGetValue(k, out var n) ? n + 1 : 1;

    private static uint Fnv1a(string s)
    {
        uint h = 2166136261;
        foreach (var ch in s) { h ^= ch; h *= 16777619; }
        return h;
    }
}
