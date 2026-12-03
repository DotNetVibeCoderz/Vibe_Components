using System.Text.Json.Nodes;
using CivilEngineering.Agents;
using CivilEngineering.Agents.Tools;
using CivilEngineering.AI.Chat;
using CivilEngineering.AI.Providers;
using CivilEngineering.AI.Rag;
using CivilEngineering.Cli.Mcp;

namespace CivilEngineering.Cli.Commands;

/// <summary><c>cenet ask</c>, <c>cenet rag</c> and <c>cenet mcp</c>.</summary>
internal static class AssistantCommands
{
    private static readonly Option Provider = new("provider", "name", ("Language-model provider, default from the environment", "Penyedia model bahasa, bawaan dari variabel lingkungan"),
        Choices: ["anthropic", "openai", "azure", "gemini", "ollama", "openai-compatible"]);
    private static readonly Option Model = new("model", "id", ("Model id", "ID model"));
    private static readonly Option Offline = new("offline", null, ("Do not use a language model", "Jangan gunakan model bahasa"));

    public static Command Ask() => new("ask", ("Ask an engineering question (works offline)", "Ajukan pertanyaan teknik (bisa offline)"))
    {
        Arguments = [new("question", ("Question in English or Indonesian", "Pertanyaan dalam bahasa Inggris atau Indonesia"), Many: true)],
        Options = [Provider, Model, Offline, new("verbose", null, ("Show the tool calls", "Tampilkan pemanggilan alat")), ToolCommand.JsonOption],
        Examples =
        [
            "cenet ask \"Hitung debit rencana metode rasional dengan C = 0,7, intensitas 100 mm/jam dan luas 12 ha\"", "cenet ask --offline \"Check WF 300x150 with Mu 60 kNm and length 4 m\"",
            "cenet ask --provider anthropic \"Summarise office.ifc and list its clashes\"",
        ],
        Run = async c =>
        {
            var client = CreateClient(c);
            string question = string.Join(' ', c.Args.Positionals);
            bool verbose = c.Args.Has("verbose");
            var copilot = new EngineeringCopilot(client);
            var answer = await Guard(c, () => copilot.AskAsync(question, verbose
                ? s => { foreach (var i in s.ToolInvocations) c.Term.Note($"{i.Call.Name} {i.Call.Arguments.GetRawText()} -> {(i.IsError ? i.Result : $"{i.Result.Length} chars, {i.Duration.TotalMilliseconds:0} ms")}"); }
                : null, c.Cancellation)).ConfigureAwait(false);
            if (verbose && client is null)
                foreach (var i in answer.ToolInvocations) c.Term.Note($"{i.Call.Name} {i.Call.Arguments.GetRawText()}");

            if (c.Args.Has("json"))
                c.Term.Json(new JsonObject
                {
                    ["question"] = question, ["answer"] = answer.Text, ["succeeded"] = answer.Succeeded, ["agent"] = answer.Agent, ["model"] = client is null ? null : c.Args.Get("model") ?? client.Model,
                    ["tools"] = ToolJson.Array(answer.ToolInvocations, i => new JsonObject
                    {
                        ["name"] = i.Call.Name, ["arguments"] = JsonNode.Parse(i.Call.Arguments.GetRawText()), ["is_error"] = i.IsError, ["result"] = Parse(i.Result),
                    }),
                    ["input_tokens"] = answer.Usage.InputTokens, ["output_tokens"] = answer.Usage.OutputTokens,
                });
            else
            {
                c.Term.Markdown(answer.Text);
                if (answer.UsedLlm) c.Term.Note($"{answer.Agent}, {client!.Provider}, {answer.Usage.InputTokens} + {answer.Usage.OutputTokens} tokens");
            }
            return answer.Succeeded ? ExitCodes.Ok : ExitCodes.Error;
        },
    };

    public static Command Rag() => new Command("rag", ("Question answering over your documents", "Tanya jawab atas dokumen Anda")).Add(
        new Command("ask", ("Answer from .md and .txt files, with sources", "Jawab dari berkas .md dan .txt, dengan sumber"))
        {
            Arguments = [new("question", ("Question", "Pertanyaan"), Many: true)],
            Options = [new("docs", "dir", ("Folder with .md and .txt files", "Folder berisi berkas .md dan .txt"), true), new("top", "n", ("Passages to use", "Jumlah kutipan yang dipakai"), Default: "5"), Provider, Model, Offline, ToolCommand.JsonOption],
            Examples = ["cenet rag ask --docs docs/ \"What concrete cover is required for footings?\""],
            Run = async c =>
            {
                string docs = c.Args.Get("docs")!;
                if (!Directory.Exists(docs)) throw new CliException(c.T($"Folder not found: {docs}", $"Folder tidak ditemukan: {docs}"));
                var client = CreateClient(c);
                var rag = new RagPipeline(client, options: new RagOptions { TopK = c.Args.Integer("top", 1, 50) });
                await rag.AddDirectoryAsync(docs, cancellationToken: c.Cancellation).ConfigureAwait(false);
                if (rag.DocumentCount == 0) throw new CliException(c.T($"No .md or .txt files in {docs}.", $"Tidak ada berkas .md atau .txt di {docs}."));
                c.Term.Note(c.T($"{rag.DocumentCount} documents, {rag.ChunkCount} passages", $"{rag.DocumentCount} dokumen, {rag.ChunkCount} kutipan"));
                var a = await Guard(c, () => rag.AskAsync(string.Join(' ', c.Args.Positionals), c.Cancellation)).ConfigureAwait(false);
                if (c.Args.Has("json"))
                    c.Term.Json(new JsonObject
                    {
                        ["question"] = a.Question, ["answer"] = a.Answer, ["used_llm"] = a.UsedLlm,
                        ["sources"] = ToolJson.Array(a.Sources, s => new JsonObject { ["number"] = s.Number, ["title"] = s.Chunk.DocumentTitle, ["heading"] = s.Chunk.Heading, ["file"] = s.Chunk.Source, ["score"] = ToolJson.Num(s.Score) }),
                    });
                else c.Term.Markdown(a.ToMarkdown());
                return a.Sources.Count > 0 ? ExitCodes.Ok : ExitCodes.Error;
            },
        });

    public static Command Mcp() => new("mcp", ("Run a Model Context Protocol server on stdin/stdout", "Jalankan server Model Context Protocol pada stdin/stdout"))
    {
        Options = [new("root", "dir", ("Only read files inside this folder; relative paths start here", "Hanya baca berkas di dalam folder ini; jalur relatif dimulai dari sini"))],
        Examples = ["claude mcp add cenet -- cenet mcp", "cenet mcp --root ./models"],
        Run = async c =>
        {
            string? root = c.Args.Get("root");
            if (root is not null && !Directory.Exists(root)) throw new CliException(c.T($"Folder not found: {root}", $"Folder tidak ditemukan: {root}"));
            var context = root is null ? new EngineeringToolContext() : new EngineeringToolContext { WorkingDirectory = Path.GetFullPath(root), RestrictToWorkingDirectory = true };
            var server = new McpServer(EngineeringAgents.CreateToolRegistry(context));
            c.Term.Note($"cenet MCP server, {server.ToolCount} tools, protocol {McpServer.LatestProtocol}");
            await server.RunAsync(c.Environment.Input, c.Term.Out, c.Cancellation).ConfigureAwait(false);
            return ExitCodes.Ok;
        },
    };

    /// <summary>Creates the client from the environment and --provider/--model; null means offline mode.</summary>
    private static ILlmClient? CreateClient(CommandContext c)
    {
        string? provider = c.Args.Get("provider"), model = c.Args.Get("model");
        if (c.Args.Has("offline"))
        {
            if (provider is not null || model is not null) throw new UsageException(c.T("--offline cannot be combined with --provider or --model.", "--offline tidak dapat digabung dengan --provider atau --model."));
            return null;
        }
        var settings = LlmClientFactory.SettingsFromEnvironment(name => name switch
        {
            "CENET_LLM_PROVIDER" when provider is not null => provider,
            "CENET_LLM_MODEL" when model is not null => model,
            _ => c.Environment.GetVariable(name),
        });
        if (settings is not null) return c.Environment.CreateClient(settings);
        if (model is not null) throw new CliException(c.T("--model needs a provider: use --provider or set an API key variable.", "--model memerlukan penyedia: gunakan --provider atau atur variabel kunci API."));
        c.Term.Note(c.T("No language model configured: answering offline.", "Model bahasa belum dikonfigurasi: menjawab secara offline."));
        return null;
    }

    private static async Task<T> Guard<T>(CommandContext c, Func<Task<T>> action)
    {
        try { return await action().ConfigureAwait(false); }
        catch (Exception ex) when (ex is LlmException or HttpRequestException || (ex is TaskCanceledException && !c.Cancellation.IsCancellationRequested))
        {
            throw new CliException($"{ex.Message}\n{c.T("Use --offline to answer without a language model.", "Gunakan --offline untuk menjawab tanpa model bahasa.")}");
        }
    }

    private static JsonNode? Parse(string result)
    {
        try { return JsonNode.Parse(result); }
        catch (System.Text.Json.JsonException) { return result; }
    }
}
