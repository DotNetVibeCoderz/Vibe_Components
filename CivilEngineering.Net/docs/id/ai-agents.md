# AI dan agen

[English](../en/ai-agents.md) | Bahasa Indonesia

`CivilEngineering.AI` menghubungkan program Anda dengan model bahasa, memungkinkan model memanggil perhitungan Anda, dan menjawab pertanyaan dari dokumen teknik. Bagian pencarian dokumennya juga bekerja offline, tanpa API key.

```bash
dotnet add package CivilEngineering.AI
```

Blok kode di halaman ini membentuk satu program. Versi siap jalannya ada di [samples/EngineeringRag](../../samples/EngineeringRag/Program.cs).

## Bertanya ke dokumen secara offline

```csharp
using CivilEngineering.AI.Rag;

var rag = new RagPipeline();
rag.AddText("Project specification", """
    # Concrete
    Columns and beams use concrete with f'c 30 MPa.
    The concrete cover of exterior columns is 40 mm.
    """, source: "spec.md");

RagAnswer answer = await rag.AskAsync("What is the concrete cover of exterior columns?");
Console.WriteLine(answer.ToMarkdown());     // answer with [n] citations and a source list
```

Tanpa model, pipeline memeringkat teks dengan BM25 dan mengutip kalimat terbaik. Berikan `ILlmClient` agar jawabannya ditulis oleh model, dan `IEmbeddingClient` untuk menambahkan pencarian vektor. Kedua peringkat itu lalu digabungkan dengan reciprocal rank fusion.

`AddFileAsync` dan `AddDirectoryAsync` membaca berkas `.txt` dan `.md`. Daftarkan loader untuk format lain:

```csharp
rag.Loaders.Register(new DelegateDocumentLoader([".csv"], (path, ct) => File.ReadAllTextAsync(path, ct)));
```

## Menghubungkan model

```csharp
using CivilEngineering.AI.Chat;
using CivilEngineering.AI.Providers;

if (LlmClientFactory.TryFromEnvironment(out ILlmClient? llm))
    Console.WriteLine($"Using {llm.Provider}, model {llm.Model}");
else
    Console.WriteLine("No provider is configured, staying offline.");
```

| Variabel | Arti |
|---|---|
| `CENET_LLM_PROVIDER` | `anthropic`, `openai`, `azure`, `gemini`, `ollama`, atau `openai-compatible`. Bila kosong, penyedia pertama yang terkonfigurasi dipakai: Anthropic, Azure OpenAI, OpenAI, Gemini, Ollama |
| `CENET_LLM_MODEL` | Pengganti id model |
| `ANTHROPIC_API_KEY` | Claude (opsional `ANTHROPIC_WORKSPACE_ID` untuk key yang tidak terikat ke satu workspace) |
| `OPENAI_API_KEY`, `OPENAI_BASE_URL`, `OPENAI_MODEL` | OpenAI dan server yang kompatibel |
| `AZURE_OPENAI_ENDPOINT`, `AZURE_OPENAI_KEY`, `AZURE_OPENAI_DEPLOYMENT` | Azure OpenAI |
| `GEMINI_API_KEY` | Gemini |
| `OLLAMA_BASE_URL`, `OLLAMA_MODEL` | Model lokal dengan Ollama. Isi URL-nya (`http://localhost:11434`) atau `CENET_LLM_PROVIDER=ollama` untuk memilihnya |

Baca key dari environment atau penyimpanan rahasia. Jangan pernah menuliskannya di source code. `LlmClientFactory.Create` menerima pengaturan eksplisit bila Anda sudah memilikinya:

```csharp
ILlmClient local = LlmClientFactory.Create(new LlmClientSettings(LlmProvider.Ollama) { Model = "llama3.1" });
Console.WriteLine($"{local.Provider}: {local.Model}");
```

## Biarkan model memakai perhitungan Anda

Model bahasa tidak andal dalam berhitung. Berikan tool dan biarkan library yang menghitung.

```csharp
using System.Globalization;
using CivilEngineering.AI.Agents;
using CivilEngineering.AI.Tools;

Tool beamMoment = Tool.Create(
    "simple_beam_moment",
    "Maximum bending moment (kN.m) of a simply supported beam under a uniform load.",
    JsonSchema.Object()
        .Number("span_m", "Span in metres", minimum: 0)
        .Number("load_kn_per_m", "Uniform load in kN/m"),
    args => (args.GetRequiredDouble("load_kn_per_m") * Math.Pow(args.GetRequiredDouble("span_m"), 2) / 8)
        .ToString("F2", CultureInfo.InvariantCulture));

if (llm is not null && args.Contains("--live"))
{
    AgentResult result = await AgentLoop.RunAsync(
        llm, "A 6 m simply supported beam carries 20 kN/m. What is the maximum moment?", [beamMoment],
        systemPrompt: "You are a structural engineer. Use the tools for every calculation.");
    Console.WriteLine(result.FinalText);
    foreach (ToolInvocation call in result.ToolInvocations)
        Console.WriteLine($"  {call.Call.Name} -> {call.Result}");
}
```

`AgentLoop` memanggil model, menjalankan tool yang diminta secara paralel, mengembalikan hasilnya, dan mengulanginya sampai model menjawab atau `maxSteps` tercapai. Periksa `AgentResult.ReachedMaxSteps` dan `FinishReason` sebelum mempercayai jawabannya. Tool yang melempar exception mengirim pesan kesalahan ke model, bukan menghentikan loop.

## Agen teknik dan server MCP

`CivilEngineering.Agents` dibangun di atas modul ini. Paket tersebut menyediakan agen untuk pertanyaan struktur, BIM, hidrologi, lingkungan, transportasi, dan biaya, serta mode offline bila tidak ada model. Perintah `cenet` menyediakan tool teknik yang sama bagi asisten AI sebagai server MCP. Lihat [CLI dan server MCP](cli.md) untuk penyiapan dan daftar perintahnya.

## Tipe utama

| Tipe | Kegunaan |
|---|---|
| `ILlmClient`, `ChatMessage`, `ChatOptions`, `ChatResponse` | Chat yang netral terhadap penyedia, dengan streaming |
| `AnthropicClient`, `OpenAiCompatibleClient`, `GeminiClient`, `LlmClientFactory` | Penyedia |
| `Tool`, `ToolRegistry`, `JsonSchema`, `AgentLoop` | Pemanggilan tool |
| `RagPipeline`, `RagAnswer`, `DocumentLoaderRegistry` | Tanya jawab dokumen |
| `Bm25Index`, `InMemoryVectorStore`, `HybridRetriever`, `TextChunker` | Komponen pencarian |

## Batasan

- Jawaban model bisa salah walaupun tool-nya benar. Insinyur harus meninjaunya.
- Semantic Kernel bukan dependensi. Paket adapternya direncanakan pada fase 4.
- PDF, DOCX, dan gambar hasil pindai memerlukan loader buatan Anda.
- Penyimpanan vektor berada di memori dan menelusuri setiap baris. Cocok untuk puluhan ribu potongan teks.
- Jawaban offline berupa kutipan kalimat, bukan rangkuman.
- Untuk Claude, `Temperature` dan `TopP` tidak dikirim pada versi API bawaan. `ToolChoiceMode.Required` dikirim sebagai pilihan tool otomatis, jadi model masih bisa menjawab tanpa memanggil tool.
- Tidak ada percobaan ulang otomatis. Gunakan `LlmException.IsTransient` untuk memutuskan apakah perlu mencoba lagi.
