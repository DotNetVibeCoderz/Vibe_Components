# AI and agents

English | [Bahasa Indonesia](../id/ai-agents.md)

`CivilEngineering.AI` connects your program to language models, lets them call your calculations, and answers questions from engineering documents. The retrieval part also works offline, with no API key.

```bash
dotnet add package CivilEngineering.AI
```

The code blocks on this page form one program. [samples/EngineeringRag](../../samples/EngineeringRag/Program.cs) is the runnable version.

## Ask documents offline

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

Without a model the pipeline ranks text with BM25 and quotes the best sentences. Pass an `ILlmClient` to have the answer written by a model, and an `IEmbeddingClient` to add vector search. Both rankings are then combined with reciprocal rank fusion.

`AddFileAsync` and `AddDirectoryAsync` read `.txt` and `.md` files. Register a loader for other formats:

```csharp
rag.Loaders.Register(new DelegateDocumentLoader([".csv"], (path, ct) => File.ReadAllTextAsync(path, ct)));
```

## Connect a model

```csharp
using CivilEngineering.AI.Chat;
using CivilEngineering.AI.Providers;

if (LlmClientFactory.TryFromEnvironment(out ILlmClient? llm))
    Console.WriteLine($"Using {llm.Provider}, model {llm.Model}");
else
    Console.WriteLine("No provider is configured, staying offline.");
```

| Variable | Meaning |
|---|---|
| `CENET_LLM_PROVIDER` | `anthropic`, `openai`, `azure`, `gemini`, `ollama` or `openai-compatible`. When empty, the first configured provider is used: Anthropic, Azure OpenAI, OpenAI, Gemini, Ollama |
| `CENET_LLM_MODEL` | Model id override |
| `ANTHROPIC_API_KEY` | Claude (optional `ANTHROPIC_WORKSPACE_ID` for keys not scoped to a workspace) |
| `OPENAI_API_KEY`, `OPENAI_BASE_URL`, `OPENAI_MODEL` | OpenAI and compatible servers |
| `AZURE_OPENAI_ENDPOINT`, `AZURE_OPENAI_KEY`, `AZURE_OPENAI_DEPLOYMENT` | Azure OpenAI |
| `GEMINI_API_KEY` | Gemini |
| `OLLAMA_BASE_URL`, `OLLAMA_MODEL` | Local models with Ollama. Set the URL (`http://localhost:11434`) or `CENET_LLM_PROVIDER=ollama` to select it |

Read keys from the environment or a secret store. Never write them in source code. `LlmClientFactory.Create` accepts explicit settings when you already have them:

```csharp
ILlmClient local = LlmClientFactory.Create(new LlmClientSettings(LlmProvider.Ollama) { Model = "llama3.1" });
Console.WriteLine($"{local.Provider}: {local.Model}");
```

## Let the model calculate

Language models are unreliable at arithmetic. Give them a tool and let the library compute.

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

`AgentLoop` calls the model, runs the requested tools in parallel, returns the results and repeats until the model answers or `maxSteps` is reached. Check `AgentResult.ReachedMaxSteps` and `FinishReason` before you trust an answer. A tool that throws returns an error to the model instead of ending the loop.

## Engineering agents and the MCP server

`CivilEngineering.Agents` builds on this module. It provides agents for structural, BIM, hydrology, environment, transport and cost questions, and an offline mode for when no model is available. The `cenet` command-line tool exposes the same engineering tools to AI assistants as an MCP server. See [CLI and MCP server](cli.md) for setup and commands.

## Main types

| Type | Use |
|---|---|
| `ILlmClient`, `ChatMessage`, `ChatOptions`, `ChatResponse` | Provider-neutral chat, with streaming |
| `AnthropicClient`, `OpenAiCompatibleClient`, `GeminiClient`, `LlmClientFactory` | Providers |
| `Tool`, `ToolRegistry`, `JsonSchema`, `AgentLoop` | Tool calling |
| `RagPipeline`, `RagAnswer`, `DocumentLoaderRegistry` | Document questions |
| `Bm25Index`, `InMemoryVectorStore`, `HybridRetriever`, `TextChunker` | Retrieval parts |

## Limitations

- Model answers can be wrong even when the tools are right. An engineer must review them.
- Semantic Kernel is not a dependency. An adapter package is planned for phase 4.
- PDF, DOCX and scanned drawings need your own loader.
- The vector store is in memory and searches every row. It suits tens of thousands of chunks.
- Offline answers are extracted sentences, not written summaries.
- For Claude, `Temperature` and `TopP` are not sent with the default API version. `ToolChoiceMode.Required` is sent as automatic tool choice, so the model may still answer without calling a tool.
- There is no automatic retry. Use `LlmException.IsTransient` to decide whether to try again.
