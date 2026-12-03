using System.Net.Http.Headers;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using CivilEngineering.AI.Chat;

namespace CivilEngineering.AI.Rag;

/// <summary>Computes embedding vectors for texts.</summary>
public interface IEmbeddingClient
{
    /// <summary>Model id.</summary>
    string Model { get; }

    /// <summary>Embeds <paramref name="inputs"/>, returning one vector per input in the same order.</summary>
    Task<float[][]> EmbedAsync(IReadOnlyList<string> inputs, CancellationToken cancellationToken = default);
}

/// <summary>Options for <see cref="OpenAiEmbeddingClient"/>.</summary>
public sealed record OpenAiEmbeddingOptions
{
    /// <summary>Base URL ending before <c>/embeddings</c> (OpenAI, Ollama <c>/v1</c>, vLLM, ...).</summary>
    public string BaseUrl { get; init; } = "https://api.openai.com/v1";

    /// <summary>Bearer key (optional for local servers).</summary>
    public string? ApiKey { get; init; }

    /// <summary>Embedding model.</summary>
    public string Model { get; init; } = "text-embedding-3-small";

    /// <summary>Optional output dimensions (text-embedding-3 models support shortening).</summary>
    public int? Dimensions { get; init; }

    /// <summary>Maximum inputs per request.</summary>
    public int BatchSize { get; init; } = 96;

    /// <summary>Azure OpenAI deployment; when set the Azure URL scheme and <c>api-key</c> header are used.</summary>
    public string? AzureDeployment { get; init; }

    /// <summary>Azure API version.</summary>
    public string AzureApiVersion { get; init; } = "2024-10-21";
}

/// <summary>Client for OpenAI-compatible <c>POST /embeddings</c> endpoints (https://platform.openai.com/docs/api-reference/embeddings).</summary>
public sealed class OpenAiEmbeddingClient : IEmbeddingClient, IDisposable
{
    private readonly OpenAiEmbeddingOptions _options;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    /// <summary>Creates the client.</summary>
    public OpenAiEmbeddingClient(OpenAiEmbeddingOptions options, HttpClient? httpClient = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
    }

    /// <inheritdoc />
    public string Model => _options.Model;

    private Uri Endpoint => _options.AzureDeployment is { } dep
        ? new Uri($"{_options.BaseUrl.TrimEnd('/')}/openai/deployments/{Uri.EscapeDataString(dep)}/embeddings?api-version={Uri.EscapeDataString(_options.AzureApiVersion)}")
        : new Uri(_options.BaseUrl.TrimEnd('/') + "/embeddings");

    /// <inheritdoc />
    public async Task<float[][]> EmbedAsync(IReadOnlyList<string> inputs, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        var result = new float[inputs.Count][];
        var batch = Math.Max(1, _options.BatchSize);
        for (var start = 0; start < inputs.Count; start += batch)
        {
            var count = Math.Min(batch, inputs.Count - start);
            var body = JsonText.BuildBytes(w =>
            {
                w.WriteStartObject();
                w.WriteString("model", _options.Model);
                w.WriteStartArray("input");
                for (var i = 0; i < count; i++) w.WriteStringValue(inputs[start + i]);
                w.WriteEndArray();
                if (_options.Dimensions is { } d) w.WriteNumber("dimensions", d);
                w.WriteString("encoding_format", "float");
                w.WriteEndObject();
            });
            using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = new ByteArrayContent(body) };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            if (!string.IsNullOrEmpty(_options.ApiKey))
            {
                if (_options.AzureDeployment is not null) request.Headers.TryAddWithoutValidation("api-key", _options.ApiKey);
                else request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _options.ApiKey);
            }
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new LlmException("embeddings", $"HTTP {(int)response.StatusCode}", (int)response.StatusCode, text);
            using var doc = JsonDocument.Parse(text);
            var data = doc.RootElement.GetProperty("data");
            var ordinal = 0;
            foreach (var item in data.EnumerateArray())
            {
                var index = item.TryGetProperty("index", out var ix) && ix.TryGetInt32(out var iv) ? iv : ordinal;
                ordinal++;
                var emb = item.GetProperty("embedding");
                var vec = new float[emb.GetArrayLength()];
                var j = 0;
                foreach (var v in emb.EnumerateArray()) vec[j++] = v.GetSingle();
                if (index < 0 || index >= count) throw new LlmException("embeddings", $"Embedding index {index} out of range.");
                result[start + index] = vec;
            }
            for (var i = 0; i < count; i++)
                if (result[start + i] is null) throw new LlmException("embeddings", $"Missing embedding for input {start + i}.");
        }
        return result;
    }

    /// <summary>Releases the owned <see cref="HttpClient"/>.</summary>
    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}

/// <summary>SIMD vector maths using <see cref="Vector{T}"/>.</summary>
public static class VectorMath
{
    /// <summary>Dot product.</summary>
    public static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length != b.Length) throw new ArgumentException("Vectors must have the same length.");
        var i = 0;
        float sum = 0;
        if (Vector.IsHardwareAccelerated && a.Length >= Vector<float>.Count)
        {
            var va = MemoryMarshal.Cast<float, Vector<float>>(a);
            var vb = MemoryMarshal.Cast<float, Vector<float>>(b);
            var acc = Vector<float>.Zero;
            for (var k = 0; k < va.Length; k++) acc += va[k] * vb[k];
            sum = Vector.Sum(acc);
            i = va.Length * Vector<float>.Count;
        }
        for (; i < a.Length; i++) sum += a[i] * b[i];
        return sum;
    }

    /// <summary>Euclidean norm.</summary>
    public static float Norm(ReadOnlySpan<float> a) => MathF.Sqrt(Dot(a, a));

    /// <summary>Cosine similarity in [-1, 1]; 0 when either vector is zero.</summary>
    public static float CosineSimilarity(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var na = Norm(a);
        var nb = Norm(b);
        return na == 0 || nb == 0 ? 0 : Dot(a, b) / (na * nb);
    }

    /// <summary>Normalises <paramref name="v"/> to unit length in place.</summary>
    public static void NormalizeInPlace(Span<float> v)
    {
        var n = Norm(v);
        if (n == 0) return;
        var inv = 1f / n;
        var i = 0;
        if (Vector.IsHardwareAccelerated && v.Length >= Vector<float>.Count)
        {
            var vv = MemoryMarshal.Cast<float, Vector<float>>(v);
            for (var k = 0; k < vv.Length; k++) vv[k] *= inv;
            i = vv.Length * Vector<float>.Count;
        }
        for (; i < v.Length; i++) v[i] *= inv;
    }
}

/// <summary>
/// In-memory vector store with brute-force cosine search. Vectors are normalised on insert and stored contiguously,
/// so a query is one SIMD dot product per row. Suitable for tens of thousands of chunks.
/// </summary>
public sealed class InMemoryVectorStore
{
    private float[] _data = [];
    private readonly List<DocumentChunk> _chunks = [];
    private readonly object _gate = new();

    /// <summary>Vector dimension (0 until the first insert).</summary>
    public int Dimensions { get; private set; }

    /// <summary>Number of stored vectors.</summary>
    public int Count { get { lock (_gate) return _chunks.Count; } }

    /// <summary>Adds a chunk with its embedding.</summary>
    public void Add(DocumentChunk chunk, ReadOnlySpan<float> vector)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        if (vector.Length == 0) throw new ArgumentException("Empty vector.", nameof(vector));
        lock (_gate)
        {
            if (Dimensions == 0) Dimensions = vector.Length;
            else if (vector.Length != Dimensions) throw new ArgumentException($"Expected {Dimensions} dimensions, got {vector.Length}.", nameof(vector));
            var needed = (_chunks.Count + 1) * Dimensions;
            if (_data.Length < needed) Array.Resize(ref _data, Math.Max(needed, _data.Length * 2));
            var row = _data.AsSpan(_chunks.Count * Dimensions, Dimensions);
            vector.CopyTo(row);
            VectorMath.NormalizeInPlace(row);
            _chunks.Add(chunk);
        }
    }

    /// <summary>Returns the <paramref name="topK"/> most similar chunks (cosine), best first.</summary>
    public IReadOnlyList<RetrievalHit> Search(ReadOnlySpan<float> query, int topK = 5, double minScore = 0)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(topK, 1);
        lock (_gate)
        {
            if (_chunks.Count == 0) return [];
            if (query.Length != Dimensions) throw new ArgumentException($"Expected {Dimensions} dimensions, got {query.Length}.", nameof(query));
            var q = query.ToArray();
            VectorMath.NormalizeInPlace(q);
            var scores = new double[_chunks.Count];
            for (var i = 0; i < scores.Length; i++)
            {
                var s = VectorMath.Dot(q, _data.AsSpan(i * Dimensions, Dimensions));
                scores[i] = s >= minScore ? Math.Max(s, 1e-12) : 0;
            }
            return Bm25Index.TopK(scores, topK, _chunks);
        }
    }
}
