using System.CommandLine;
using OilGas.AI.Llm;
using OilGas.DigitalTwin;

namespace OilGas.Cli;

internal static partial class Commands
{
    /// <summary>SCADA / digital twin / AI commands.</summary>
    private static IEnumerable<Command> OperationsCommands() => [Field(), Copilot(), .. Phase4Commands()];

    private static Command Field()
    {
        var hours = Opt("--hours", "Simulated hours to run", 2);
        var fault = new Option<DemoScenario?>("--fault") { Description = "EspDegradation | PipelineLeak | CompressorTrip | SeparatorHighLevel | WellSlugging" };
        var wells = new Option<int>("--wells") { Description = "Number of wells", DefaultValueFactory = _ => 4 };
        var cmd = new Command("field", "Run the simulated digital oilfield (SCADA → alarms → historian → twin → anomalies → work orders).") { hours, fault, wells };
        cmd.SetAction(async (pr, ct) =>
        {
            await using var field = DemoOilfield.Create(new DemoOilfieldOptions { WellCount = pr.GetValue(wells) });
            await field.StepAsync(TimeSpan.FromMinutes(20), ct);
            if (pr.GetValue(fault) is { } f) { field.InjectFault(f, f == DemoScenario.EspDegradation ? 1 : 0); Console.WriteLine($"Injected {f}"); }
            int steps = (int)(pr.GetValue(hours) * 60);
            for (int i = 0; i < steps; i++) await field.StepAsync(TimeSpan.FromMinutes(1), ct);
            var s = field.GetSnapshot();
            Out.Title($"Digital oilfield · {field.SimulationTime:yyyy-MM-dd HH:mm}");
            foreach (var (k, v) in s.Kpis) Out.KV(k, v, field.Twin.KpiUnit(k), "N3");
            Out.KV("Active alarms", s.ActiveAlarms.ToString());
            Console.WriteLine();
            Out.Table(["time", "tag", "value", "expected", "detector"], s.RecentAnomalies.TakeLast(10).Select(a =>
                new[] { a.Timestamp.ToString("HH:mm"), a.Tag, Out.F(a.Value), Out.F(a.Expected), a.Detector }));
            Console.WriteLine();
            Out.Table(["work_order", "asset", "title", "status"], field.WorkOrders.All.Take(10).Select(w => new[] { w.Id, w.AssetId, w.Title, w.Status.ToString() }));
            return 0;
        });
        return cmd;
    }

    private static Command Copilot()
    {
        var question = new Argument<string>("question") { Description = "Question for the engineering copilot" };
        var cmd = new Command("copilot", "Ask the LLM engineering copilot (uses OILGAS_LLM_API_KEY, OILGAS_LLM_BASE_URL, OILGAS_LLM_MODEL).") { question };
        cmd.SetAction(async (pr, ct) =>
        {
            var options = LlmOptions.FromEnvironment();
            if (string.IsNullOrWhiteSpace(options.ApiKey))
                return Out.Error("set OILGAS_LLM_API_KEY (and OILGAS_LLM_BASE_URL / OILGAS_LLM_MODEL for non-OpenAI endpoints).");
            var copilot = new OilGasCopilot(new OpenAiChatClient(options), CopilotTools.CreateDefault());
            copilot.ToolInvoked += (call, result) =>
            {
                Console.ForegroundColor = ConsoleColor.DarkYellow;
                Console.WriteLine($"  ⚙ {call.Name}({call.ArgumentsJson}) → {result}");
                Console.ResetColor();
            };
            try
            {
                var answer = await copilot.AskAsync(pr.GetValue(question)!, ct);
                Console.WriteLine();
                Console.WriteLine(answer);
                if (copilot.LastUsage is { } u) Console.WriteLine($"\n[{options.Model} · {u.TotalTokens:N0} tokens]");
                return 0;
            }
            catch (HttpRequestException ex)
            {
                return Out.Error($"LLM request failed: {ex.Message}");
            }
        });
        return cmd;
    }
}
