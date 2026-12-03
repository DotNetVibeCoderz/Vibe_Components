using CivilEngineering.AI.Rag;

namespace CivilEngineering.Gallery.Shared.Samples.Ai;

public sealed class OfflineRagSample : Sample
{
    public override string Id => "offline-rag";
    public override SampleCategory Category => SampleCategory.Ai;
    public override LocalizedText Title => "Ask your specifications a question | Tanyakan spesifikasi proyek Anda";
    public override LocalizedText Summary =>
        "Search project documents and answer with citations, with no AI service and no internet connection. | " +
        "Cari dokumen proyek dan jawab dengan kutipan, tanpa layanan AI dan tanpa koneksi internet.";
    public override LocalizedText About => new(
        "Documents are split at headings, indexed with BM25 and ranked against the question. Without a language model the pipeline returns the best matching sentences and cites their sources, so every statement can be checked.\n\nPass an `ILlmClient` (Claude, OpenAI-compatible, Gemini or Ollama) and the same pipeline writes a fluent answer from the same sources. The three documents here are short examples written for this gallery, in English and Indonesian.",
        "Dokumen dipecah menurut judul, diindeks dengan BM25, dan diurutkan terhadap pertanyaan. Tanpa model bahasa, pipeline mengembalikan kalimat yang paling cocok beserta sumbernya sehingga setiap pernyataan dapat diperiksa.\n\nBerikan `ILlmClient` (Claude, yang kompatibel OpenAI, Gemini, atau Ollama) dan pipeline yang sama menulis jawaban yang mengalir dari sumber yang sama. Tiga dokumen di sini adalah contoh singkat untuk galeri ini, dalam bahasa Inggris dan Indonesia.");
    public override IReadOnlyList<string> Tags => ["RAG", "BM25", "offline"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new TextParameter("question", "Question | Pertanyaan", "What concrete cover do footings cast against soil need?",
        [
            "What concrete cover do footings cast against soil need?", "When can formwork under slabs be removed?", "Berapa kepadatan minimum lapis pondasi atas?",
            "How often must pile integrity be tested?", "Berapa suhu minimum aspal saat dihampar?",
        ]),
        new NumberParameter("sources", "Sources to read | Jumlah sumber", 4, 1, 8),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        var rag = new RagPipeline(options: new RagOptions { TopK = p.Integer("sources"), ExtractiveSentences = 3 });   // no LLM: offline
        rag.AddText("Structural concrete specification", Concrete);
        rag.AddText("Spesifikasi perkerasan jalan", Pavement);
        rag.AddText("Foundation works method statement", Foundations);

        // Nothing here waits on I/O, so the task is already complete.
        RagAnswer answer = rag.AskAsync(p.Text("question")).GetAwaiter().GetResult();

        string text = answer.ToMarkdown();
        var result = new SampleResult()
            .Note(new LocalizedText(text, text.Replace("From the indexed documents:", "Dari dokumen terindeks:").Replace("Sources:", "Sumber:")), "Answer | Jawaban")
            .Metrics(
                new("Documents | Dokumen", rag.DocumentCount, 0), new("Passages indexed | Bagian terindeks", rag.ChunkCount, 0),
                new("Sources used | Sumber dipakai", answer.Sources.Count, 0), new("Language model | Model bahasa", answer.UsedLlm ? "Yes | Ya" : "None | Tanpa"));
        if (answer.Sources.Count == 0) return result;

        return result
            .Bars("Relevance of each source | Relevansi tiap sumber", "BM25", answer.Sources.Select(s => (LocalizedText)$"[{s.Number}] {s.Chunk.Heading ?? s.Chunk.DocumentTitle}"),
                [new("Score | Skor", [.. answer.Sources.Select(s => s.Score)], SeriesPalette.Violet)], horizontal: true)
            .Table("Passages | Bagian dokumen", ["No.", "Document | Dokumen", "Section | Bagian", "Text | Teks"],
                answer.Sources.Select(s => new LocalizedText[] { $"{s.Number}", s.Chunk.DocumentTitle, s.Chunk.Heading ?? "–", new(s.Chunk.Text, s.Chunk.Text) }));
    }

    private const string Concrete = """
        ## Concrete cover
        Concrete cover for footings cast against and permanently in contact with soil shall be at least 75 mm. Beams and columns exposed to weather shall have 50 mm cover for bars larger than D16 and 40 mm for smaller bars. Interior slabs and walls shall have 20 mm cover.
        ## Formwork removal
        Formwork under slabs may be removed when the concrete reaches 70 percent of its specified strength, proven by field-cured cylinders. Side forms of beams, columns and walls may be removed after 24 hours. Reshoring shall stay in place for at least two floors below the floor being cast.
        ## Curing
        Concrete shall be kept moist for at least seven days after casting. Curing compound may replace water curing on surfaces that receive no finish.
        ## Testing
        One set of three cylinders shall be taken for every 50 cubic metres of concrete and at least once per day. The average of three consecutive tests shall reach the specified strength, and no single test shall fall more than 3.5 MPa below it.
        """;

    private const string Pavement = """
        ## Lapis pondasi atas
        Lapis pondasi atas kelas A dipadatkan sampai kepadatan minimum 100 persen kepadatan kering maksimum modified. CBR rendaman minimum adalah 90 persen. Tebal padat setiap lapis tidak lebih dari 20 cm.
        ## Campuran beraspal panas
        Suhu minimum aspal saat dihampar adalah 130 derajat Celsius dan pemadatan awal dimulai pada suhu 125 sampai 145 derajat Celsius. Penghamparan dihentikan saat hujan atau bila permukaan basah.
        ## Pemeriksaan permukaan
        Ketidakrataan diukur dengan mistar lurus 3 meter. Penyimpangan lapis aus tidak boleh melebihi 3 mm.
        """;

    private const string Foundations = """
        ## Bored piles
        The bottom of each bored pile shall be cleaned before concreting so that sediment is less than 50 mm thick. Concrete shall be placed by tremie with its outlet at least 1.5 m inside the fresh concrete.
        ## Pile testing
        Pile integrity shall be tested on every bored pile by low-strain impact at least seven days after casting. One pile in every hundred, and at least one per site, shall be load tested to 200 percent of the working load.
        ## Excavation
        Excavations deeper than 1.5 m shall be sloped or shored. Surcharge loads shall stay at least 1 m away from the edge.
        """;
}
