using CivilEngineering.AI.Chat;
using CivilEngineering.AI.Providers;
using CivilEngineering.AI.Rag;

namespace CivilEngineering.AI.Tests;

public class RagTests
{
    private const string ConcreteSpec = """
        # Concrete Specification

        ## Cover
        Minimum concrete cover for footings cast against earth is 75 mm. Cover for beams exposed to weather is 50 mm.

        ## Curing
        Concrete shall be kept moist for at least 7 days after placement. Curing compounds may be used when approved.

        ## Strength
        The specified compressive strength f'c is 30 MPa at 28 days for all structural members.
        """;

    private const string BridgeReport = """
        # Bridge Inspection Report

        ## Bearings
        Elastomeric bearings at pier 2 show bulging and should be replaced within 12 months.

        ## Deck
        The deck has transverse cracks with widths up to 0.3 mm. Monitoring with crack gauges is recommended.
        """;

    /// <summary>Deterministic hashing embedder: bag of words into 64 buckets.</summary>
    private sealed class HashEmbedder : IEmbeddingClient
    {
        public int Calls;
        public string Model => "hash-64";

        public Task<float[][]> EmbedAsync(IReadOnlyList<string> inputs, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Calls);
            var result = new float[inputs.Count][];
            for (var i = 0; i < inputs.Count; i++)
            {
                var v = new float[64];
                foreach (var t in TextTokenizer.Tokenize(inputs[i]))
                {
                    var h = 0u;
                    foreach (var c in t) h = h * 31 + c;
                    v[h % 64] += 1;
                }
                result[i] = v;
            }
            return Task.FromResult(result);
        }
    }

    [Fact]
    public void Tokenizer_keeps_decimals_and_drops_stop_words()
    {
        var tokens = TextTokenizer.Tokenize("The crack width is 0.3 mm and the f'c is C30, yang di jembatan");
        Assert.Contains("0.3", tokens);
        Assert.Contains("c30", tokens);
        Assert.Contains("jembatan", tokens);
        Assert.DoesNotContain("the", tokens);
        Assert.DoesNotContain("yang", tokens);
    }

    [Fact]
    public void Chunker_splits_on_headings_and_respects_max_size_with_overlap()
    {
        var doc = new Document("spec", "Concrete Specification", ConcreteSpec, "spec.md");
        var chunks = TextChunker.Chunk(doc);
        Assert.Equal(3, chunks.Count);
        Assert.Equal("Concrete Specification > Cover", chunks[0].Heading);
        Assert.Contains("75 mm", chunks[0].Text);
        Assert.Equal("spec#2", chunks[2].Id);
        Assert.True(chunks[1].StartOffset > chunks[0].StartOffset);

        var longText = string.Join("\n\n", Enumerable.Range(1, 30).Select(i => $"Paragraph {i} describes load case {i} for the girder with factor 1.{i % 10}."));
        var small = TextChunker.Chunk(new Document("l", "Long", longText), new ChunkingOptions(MaxChars: 300, OverlapChars: 60));
        Assert.True(small.Count > 5);
        Assert.All(small, c => Assert.True(c.Text.Length <= 300, $"chunk {c.Index} has {c.Text.Length} chars"));
        // Overlap: the start of chunk 1 repeats the end of chunk 0.
        var tailWord = small[0].Text.Split(' ')[^1];
        Assert.Contains(tailWord, small[1].Text);

        var giant = new string('x', 50) + " " + string.Join(" ", Enumerable.Repeat("word", 400)) + ".";
        var pieces = TextChunker.Chunk(new Document("g", "G", giant), new ChunkingOptions(MaxChars: 200, OverlapChars: 0));
        Assert.All(pieces, c => Assert.True(c.Text.Length <= 200));
    }

    [Fact]
    public void Bm25_ranks_the_relevant_chunk_first()
    {
        var index = new Bm25Index();
        index.AddRange(TextChunker.Chunk(new Document("spec", "Concrete Specification", ConcreteSpec)));
        index.AddRange(TextChunker.Chunk(new Document("bridge", "Bridge Inspection Report", BridgeReport)));
        Assert.Equal(5, index.Count);

        var hits = index.Search("How long must concrete be kept moist (curing days)?", 3);
        Assert.Equal("Concrete Specification > Curing", hits[0].Chunk.Heading);
        Assert.True(hits[0].Score > (hits.Count > 1 ? hits[1].Score : 0));

        var bearing = index.Search("bearings pier replacement", 1);
        Assert.Equal("bridge", Assert.Single(bearing).Chunk.DocumentId);
        Assert.Empty(index.Search("zzzz unrelated", 3));
        Assert.True(index.Idf("bearings") > index.Idf("concrete"));
    }

    [Fact]
    public void Vector_math_and_store_cosine_search()
    {
        var a = Enumerable.Range(0, 37).Select(i => (float)Math.Sin(i)).ToArray();
        var b = Enumerable.Range(0, 37).Select(i => (float)Math.Cos(i * 0.5)).ToArray();
        var expected = a.Zip(b, (x, y) => (double)x * y).Sum() / (Math.Sqrt(a.Sum(x => (double)x * x)) * Math.Sqrt(b.Sum(x => (double)x * x)));
        Assert.Equal(expected, VectorMath.CosineSimilarity(a, b), 5);
        Assert.Equal(1.0, VectorMath.CosineSimilarity(a, a), 5);

        var store = new InMemoryVectorStore();
        DocumentChunk Chunk(string id) => new(id, id, id, null, null, id, 0, 0);
        store.Add(Chunk("x"), [1, 0, 0]);
        store.Add(Chunk("y"), [0, 2, 0]);
        store.Add(Chunk("xy"), [1, 1, 0]);
        var hits = store.Search([0.9f, 0.1f, 0], 2);
        Assert.Equal(["x", "xy"], hits.Select(h => h.Chunk.Id).ToArray());
        Assert.Throws<ArgumentException>(() => store.Add(Chunk("bad"), [1, 2]));
    }

    [Fact]
    public void Reciprocal_rank_fusion_rewards_agreement()
    {
        DocumentChunk C(string id) => new(id, "d", "d", null, null, id, 0, 0);
        var lexical = new List<RetrievalHit> { new(C("a"), 9), new(C("b"), 5), new(C("c"), 1) };
        var dense = new List<RetrievalHit> { new(C("b"), 0.9), new(C("d"), 0.8), new(C("a"), 0.7) };
        var fused = HybridRetriever.ReciprocalRankFusion([lexical, dense], 3);
        Assert.Equal("b", fused[0].Chunk.Id); // ranks 2 and 1
        Assert.Equal("a", fused[1].Chunk.Id); // ranks 1 and 3
        Assert.Equal(1.0 / 62 + 1.0 / 61, fused[0].Score, 12);
    }

    [Fact]
    public async Task Offline_pipeline_answers_with_citations_without_any_key()
    {
        var rag = new RagPipeline();
        rag.AddText("Concrete Specification", ConcreteSpec, "specs/concrete.md");
        rag.AddText("Bridge Inspection Report", BridgeReport, "reports/bridge-2026.md");

        var answer = await rag.AskAsync("What is the minimum concrete cover for footings?");
        Assert.False(answer.UsedLlm);
        Assert.Contains("75 mm", answer.Answer);
        Assert.NotEmpty(answer.Sources);
        Assert.Equal("Concrete Specification › Concrete Specification > Cover", answer.Sources[0].Chunk.Citation);
        Assert.Contains(1, answer.CitedNumbers);
        Assert.Contains("Sources:", answer.ToMarkdown());
        Assert.Contains("specs/concrete.md", answer.ToMarkdown());

        var crack = await rag.AskAsync("deck crack width");
        Assert.Contains("0.3 mm", crack.Answer);

        var none = await rag.AskAsync("helicopter rotor blade");
        Assert.Empty(none.Sources);
    }

    [Fact]
    public async Task Llm_pipeline_sends_numbered_context_and_returns_answer()
    {
        var handler = new FakeHttpHandler().RespondJson("""{"content":[{"type":"text","text":"Footings need 75 mm cover [1]."}],"stop_reason":"end_turn","usage":{"input_tokens":300,"output_tokens":12}}""");
        using var client = new AnthropicClient(new AnthropicOptions("k"), handler.CreateClient());
        var rag = new RagPipeline(client, options: new RagOptions { TopK = 2 });
        rag.AddText("Concrete Specification", ConcreteSpec, "specs/concrete.md");

        var answer = await rag.AskAsync("footing cover?");
        Assert.True(answer.UsedLlm);
        Assert.Equal([1], answer.CitedNumbers);
        Assert.Equal(312, answer.Usage.TotalTokens);
        var body = handler.Requests[0].Json;
        Assert.Contains("Cite every claim", body.GetProperty("system").GetString());
        var user = body.GetProperty("messages")[0].GetProperty("content").GetString()!;
        Assert.Contains("[1] Concrete Specification › Concrete Specification > Cover (specs/concrete.md)", user);
        Assert.Contains("Question: footing cover?", user);
        Assert.True(answer.Sources.Count <= 2);
    }

    [Fact]
    public async Task Hybrid_pipeline_embeds_lazily_once_and_retrieves()
    {
        var embedder = new HashEmbedder();
        var rag = new RagPipeline(embeddings: embedder);
        rag.AddText("Concrete Specification", ConcreteSpec);
        rag.AddText("Bridge Inspection Report", BridgeReport);
        Assert.Equal(0, embedder.Calls);

        var hits = await rag.RetrieveAsync("elastomeric bearings pier", 2);
        Assert.Equal("Bridge Inspection Report > Bearings", hits[0].Chunk.Heading);
        Assert.Equal(5, rag.VectorStore!.Count);
        var callsAfterFirst = embedder.Calls;
        await rag.RetrieveAsync("curing", 2);
        Assert.Equal(callsAfterFirst + 1, embedder.Calls); // only the query is embedded again
    }

    [Fact]
    public async Task OpenAi_embedding_client_batches_and_orders_by_index()
    {
        var handler = new FakeHttpHandler()
            .RespondJson("""{"data":[{"index":1,"embedding":[0,1]},{"index":0,"embedding":[1,0]}],"model":"m"}""")
            .RespondJson("""{"data":[{"index":0,"embedding":[0.5,0.5]}]}""");
        using var client = new OpenAiEmbeddingClient(new OpenAiEmbeddingOptions { ApiKey = "k", BatchSize = 2, Dimensions = 2 }, handler.CreateClient());
        var vectors = await client.EmbedAsync(["a", "b", "c"]);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("https://api.openai.com/v1/embeddings", handler.Requests[0].Uri.ToString());
        Assert.Equal("Bearer k", handler.Requests[0].Headers["Authorization"]);
        var body = handler.Requests[0].Json;
        Assert.Equal(2, body.GetProperty("input").GetArrayLength());
        Assert.Equal(2, body.GetProperty("dimensions").GetInt32());
        Assert.Equal([1f, 0f], vectors[0]);
        Assert.Equal([0f, 1f], vectors[1]);
        Assert.Equal([0.5f, 0.5f], vectors[2]);
    }

    [Fact]
    public async Task Loaders_read_markdown_and_custom_hook_from_directory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cenet-rag-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir, "spec.md"), ConcreteSpec);
            await File.WriteAllTextAsync(Path.Combine(dir, "notes.txt"), "Site notes: pile P12 refused at 14.5 m depth.");
            await File.WriteAllTextAsync(Path.Combine(dir, "model.ifc"), "ISO-10303-21;");
            await File.WriteAllTextAsync(Path.Combine(dir, "image.png"), "binary");

            var rag = new RagPipeline();
            rag.Loaders.Register(new DelegateDocumentLoader([".ifc"], (path, ct) =>
                Task.FromResult("# IFC model summary\n\nIfcBeam count: 42. IfcColumn count: 16. Storeys: 3.")));
            var chunks = await rag.AddDirectoryAsync(dir);
            Assert.Equal(3, rag.DocumentCount);
            Assert.True(chunks >= 5);

            var hits = await rag.RetrieveAsync("IfcBeam count", 1);
            Assert.Equal("IFC model summary", hits[0].Chunk.DocumentTitle);
            var pile = await rag.AskAsync("pile P12 depth");
            Assert.Contains("14.5 m", pile.Answer);
            await Assert.ThrowsAsync<NotSupportedException>(() => rag.AddFileAsync(Path.Combine(dir, "image.png")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
