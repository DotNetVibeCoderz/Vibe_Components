using System.Runtime.CompilerServices;
using System.Text.Json;
using CivilEngineering.Agents;
using CivilEngineering.Agents.Tools;
using CivilEngineering.AI.Agents;
using CivilEngineering.AI.Chat;
using CivilEngineering.AI.Tools;
using CivilEngineering.Integrations.SemanticKernel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Meai = Microsoft.Extensions.AI;

namespace CivilEngineering.Integrations.Tests;

public class SemanticKernelTests
{
    private static Tool RationalTool() => EngineeringAgents.CreateToolRegistry().First(t => t.Name == "hydrology_rational");

    /// <summary>An MEAI client that replays scripted responses and records every request.</summary>
    private sealed class ScriptedChatClient(params Func<IReadOnlyList<Meai.ChatMessage>, Meai.ChatResponse>[] script) : Meai.IChatClient
    {
        private int _turn;
        public List<List<Meai.ChatMessage>> Requests { get; } = [];
        public List<Meai.ChatOptions?> Options { get; } = [];

        public Task<Meai.ChatResponse> GetResponseAsync(IEnumerable<Meai.ChatMessage> messages, Meai.ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var list = messages.ToList();
            Requests.Add(list);
            Options.Add(options);
            return Task.FromResult(script[Math.Min(_turn++, script.Length - 1)](list));
        }

        public async IAsyncEnumerable<Meai.ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<Meai.ChatMessage> messages, Meai.ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var r = await GetResponseAsync(messages, options, cancellationToken);
            foreach (var u in r.ToChatResponseUpdates()) yield return u;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(Meai.ChatClientMetadata) ? new Meai.ChatClientMetadata("scripted", defaultModelId: "scripted-1") : null;

        public void Dispose() { }
    }

    /// <summary>One of our LLM clients that replays scripted responses and records every request.</summary>
    private sealed class ScriptedLlmClient(params Func<IReadOnlyList<ChatMessage>, ChatOptions?, ChatResponse>[] script) : ILlmClient
    {
        private int _turn;
        public List<IReadOnlyList<ChatMessage>> Requests { get; } = [];
        public List<ChatOptions?> Options { get; } = [];
        public string Provider => "fake";
        public string Model => "fake-1";

        public Task<ChatResponse> CompleteAsync(IReadOnlyList<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Requests.Add([.. messages]);
            Options.Add(options);
            return Task.FromResult(script[Math.Min(_turn++, script.Length - 1)](messages, options));
        }

        public async IAsyncEnumerable<ChatStreamUpdate> StreamAsync(IReadOnlyList<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var r = await CompleteAsync(messages, options, cancellationToken);
            foreach (var word in r.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries)) yield return new ChatStreamUpdate(word + " ");
            yield return new ChatStreamUpdate(null, r);
        }
    }

    private static readonly JsonElement RationalArgs = JsonText.Parse("""{"runoff_coefficient":0.6,"intensity_mm_h":100,"area_ha":50}""");

    [Fact]
    public async Task Any_meai_client_drives_our_agent_loop()
    {
        var meai = new ScriptedChatClient(
            _ => new Meai.ChatResponse(new Meai.ChatMessage(Meai.ChatRole.Assistant,
                [new Meai.FunctionCallContent("c1", "hydrology_rational", MeaiConversions.ToDictionary(RationalArgs))])) { FinishReason = Meai.ChatFinishReason.ToolCalls },
            msgs => new Meai.ChatResponse(new Meai.ChatMessage(Meai.ChatRole.Assistant, "Q is about 8.34 m3/s."))
            {
                FinishReason = Meai.ChatFinishReason.Stop,
                Usage = new Meai.UsageDetails { InputTokenCount = 10, OutputTokenCount = 5 },
            });
        var llm = new ChatClientLlmClient(meai);
        Assert.Equal("scripted", llm.Provider);
        Assert.Equal("scripted-1", llm.Model);

        var result = await AgentLoop.RunAsync(llm, "Peak flow for C 0.6, I 100 mm/h, 50 ha?", [RationalTool()], systemPrompt: "Be brief.");

        Assert.Equal("Q is about 8.34 m3/s.", result.FinalText);
        var inv = Assert.Single(result.ToolInvocations);
        Assert.False(inv.IsError);
        Assert.Contains("8.34", inv.Result);
        // The second request carries the tool result back as an MEAI FunctionResultContent.
        var toolMsg = meai.Requests[1].Single(m => m.Role == Meai.ChatRole.Tool);
        var fr = Assert.IsType<Meai.FunctionResultContent>(Assert.Single(toolMsg.Contents));
        Assert.Equal("c1", fr.CallId);
        Assert.Contains("8.34", (string)fr.Result!);
        Assert.Equal("hydrology_rational", Assert.IsAssignableFrom<Meai.AIFunctionDeclaration>(Assert.Single(meai.Options[0]!.Tools!)).Name);
        Assert.Equal(new ChatUsage(10, 5), result.Usage);
    }

    [Fact]
    public async Task Meai_streaming_is_collected_into_a_completed_response()
    {
        var meai = new ScriptedChatClient(_ => new Meai.ChatResponse(new Meai.ChatMessage(Meai.ChatRole.Assistant, "hello world")) { FinishReason = Meai.ChatFinishReason.Stop });
        var llm = new ChatClientLlmClient(meai, model: "m");
        var text = new List<string>();
        var done = await llm.StreamAsync([ChatMessage.User("hi")]).CollectAsync(text.Add);
        Assert.Equal("hello world", done.Text);
        Assert.Equal("hello world", string.Concat(text));
        Assert.Equal(ChatFinishReason.Stop, done.FinishReason);
    }

    [Fact]
    public async Task Our_client_works_inside_meai_function_invocation()
    {
        var fake = new ScriptedLlmClient(
            (_, _) => new ChatResponse(ChatMessage.Assistant(null, [new ToolCall("t1", "hydrology_rational", RationalArgs)]), ChatFinishReason.ToolCalls, new(20, 8), "fake-1"),
            (msgs, _) => new ChatResponse(ChatMessage.Assistant("Done: " + msgs[^1].Text), ChatFinishReason.Stop, new(30, 9), "fake-1"));
        using var client = Meai.FunctionInvokingChatClientBuilderExtensions.UseFunctionInvocation(new Meai.ChatClientBuilder(new LlmChatClient(fake))).Build();

        var response = await Meai.ChatClientExtensions.GetResponseAsync(client, "Peak flow?", new Meai.ChatOptions { Tools = [RationalTool().AsAIFunction()], Temperature = 0.2f, MaxOutputTokens = 300 });

        Assert.StartsWith("Done: ", response.Text);
        Assert.Contains("8.34", response.Text);
        Assert.Equal(2, fake.Requests.Count);
        var toolResult = fake.Requests[1].Single(m => m.Role == ChatRole.Tool);
        Assert.Equal("t1", toolResult.ToolCallId);
        Assert.Equal(300, fake.Options[0]!.MaxTokens);
        Assert.Equal(0.2, fake.Options[0]!.Temperature!.Value, 6);
        Assert.Equal("hydrology_rational", Assert.Single(fake.Options[0]!.Tools!).Name);
        Assert.Equal("fake", Meai.ChatClientExtensions.GetService<Meai.ChatClientMetadata>(client)?.ProviderName);
    }

    [Fact]
    public async Task Our_streaming_client_yields_meai_updates_with_tool_calls_and_usage()
    {
        var fake = new ScriptedLlmClient((_, _) => new ChatResponse(ChatMessage.Assistant("checking flow", [new ToolCall("t9", "x", JsonText.EmptyObject())]), ChatFinishReason.ToolCalls, new(3, 4), "fake-1"));
        var updates = new List<Meai.ChatResponseUpdate>();
        await foreach (var u in new LlmChatClient(fake).GetStreamingResponseAsync([new Meai.ChatMessage(Meai.ChatRole.User, "go")])) updates.Add(u);
        var response = Meai.ChatResponseExtensions.ToChatResponse(updates);
        Assert.Equal("checking flow", response.Text.Trim());
        Assert.Equal(Meai.ChatFinishReason.ToolCalls, response.FinishReason);
        Assert.Equal(4, response.Usage!.OutputTokenCount);
        Assert.Contains(response.Messages.SelectMany(m => m.Contents), c => c is Meai.FunctionCallContent { CallId: "t9" });
    }

    [Fact]
    public void Messages_round_trip_through_meai()
    {
        var call = new ToolCall("c7", "convert_units", JsonText.Parse("""{"value":1,"from":"MPa","to":"kPa"}"""));
        var original = new List<ChatMessage>
        {
            ChatMessage.System("sys"),
            ChatMessage.User("u"),
            ChatMessage.Assistant("thinking", [call]),
            ChatMessage.ToolResult("c7", "convert_units", "{\"result\":1000}", isError: true),
        };
        // Fresh MEAI messages (no RawRepresentation) exercise the field-by-field mapping.
        var meai = original.Select(m => { var x = m.ToMeai(); x.RawRepresentation = null; return x; }).ToList();
        var back = meai.ToCenet();
        Assert.Equal(original.Select(m => m.Role), back.Select(m => m.Role));
        Assert.Equal("thinking", back[2].Text);
        Assert.Equal("c7", back[2].ToolCalls[0].Id);
        Assert.Equal(1000, JsonSerializer.Deserialize<JsonElement>(back[3].Text!).GetProperty("result").GetInt32());
        Assert.Equal(1.0, back[2].ToolCalls[0].Arguments.GetProperty("value").GetDouble());
        Assert.True(back[3].IsError);
        Assert.Equal("convert_units", back[3].ToolName);
        // With RawRepresentation the original object comes back unchanged.
        Assert.Same(original[2], original[2].ToMeai().ToCenet().Single());
    }

    [Fact]
    public void Options_map_both_ways()
    {
        var ours = new ChatOptions
        {
            Model = "m", MaxTokens = 100, Temperature = 0.5, TopP = 0.9, StopSequences = ["END"], Effort = "high",
            Tools = [RationalTool().Definition], ToolChoice = ToolChoiceMode.Required,
        };
        var meai = ours.ToMeai();
        Assert.Equal(Meai.ChatToolMode.RequireAny, meai.ToolMode);
        Assert.Equal(Meai.ReasoningEffort.High, meai.Reasoning!.Effort);
        var back = meai.ToCenet();
        Assert.Equal(ours.Model, back.Model);
        Assert.Equal(ours.MaxTokens, back.MaxTokens);
        Assert.Equal(0.5, back.Temperature!.Value, 6);
        Assert.Equal(ToolChoiceMode.Required, back.ToolChoice);
        Assert.Equal("high", back.Effort);
        Assert.Equal(RationalTool().Definition.ParametersSchema.GetRawText(), back.Tools![0].ParametersSchema.GetRawText());
    }

    [Fact]
    public async Task Engineering_tools_are_kernel_functions()
    {
        var kernel = Kernel.CreateBuilder().Build().AddEngineeringPlugins();
        Assert.Contains(kernel.Plugins, p => p.Name == "hydrology");
        Assert.Equal(EngineeringAgents.CreateToolRegistry().Count, kernel.Plugins.Sum(p => p.FunctionCount));

        var fn = kernel.Plugins["hydrology"]["hydrology_rational"];
        Assert.Contains(fn.Metadata.Parameters, p => p.Name == "area_ha" && p.IsRequired);
        var result = await kernel.InvokeAsync(fn, new KernelArguments { ["runoff_coefficient"] = 0.6, ["intensity_mm_h"] = "100", ["area_ha"] = 50 });
        Assert.Contains("8.34", result.ToString());

        // Validation errors reach the caller as the tool's own message.
        var bad = await kernel.InvokeAsync(fn, new KernelArguments { ["runoff_coefficient"] = 2.0 });
        Assert.Contains("area_ha", bad.ToString());
    }

    [Fact]
    public async Task Semantic_kernel_auto_invokes_an_engineering_tool_through_our_client()
    {
        var fake = new ScriptedLlmClient(
            (_, o) => new ChatResponse(ChatMessage.Assistant(null, [new ToolCall("k1", o!.Tools!.Single(t => t.Name.EndsWith("hydrology_rational", StringComparison.Ordinal)).Name, RationalArgs)]), ChatFinishReason.ToolCalls, new(1, 1), "fake-1"),
            (msgs, _) => new ChatResponse(ChatMessage.Assistant("Peak discharge: " + msgs.Last(m => m.Role == ChatRole.Tool).Text), ChatFinishReason.Stop, new(1, 1), "fake-1"));
        var builder = Kernel.CreateBuilder();
        builder.AddCenetChatClient(fake);
        var kernel = builder.Build();
        kernel.Plugins.Add(EngineeringAgents.CreateToolRegistry().Where(t => t.Name.StartsWith("hydrology_", StringComparison.Ordinal)).AsKernelPlugin("hydrology"));

        var settings = new PromptExecutionSettings { FunctionChoiceBehavior = FunctionChoiceBehavior.Auto() };
        var answer = await kernel.InvokePromptAsync("What is the peak flow for C=0.6, I=100 mm/h and 50 ha?", new KernelArguments(settings));

        Assert.StartsWith("Peak discharge:", answer.ToString());
        Assert.Contains("8.34", answer.ToString());
        Assert.Equal(2, fake.Requests.Count);
        Assert.Contains(fake.Options[0]!.Tools!, t => t.Name.EndsWith("hydrology_rational", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Meai_functions_import_as_tools()
    {
        var fn = Meai.AIFunctionFactory.Create((double a, double b) => a * b, "multiply", "Multiplies two numbers.");
        var tool = fn.AsTool();
        var inv = await tool.InvokeAsync(new ToolCall("x", "multiply", JsonText.Parse("""{"a":6,"b":7}""")));
        Assert.False(inv.IsError);
        Assert.Equal("42", inv.Result);
    }
}
