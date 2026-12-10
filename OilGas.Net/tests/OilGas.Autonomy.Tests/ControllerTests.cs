using OilGas.AssetManagement;
using OilGas.Autonomy.Agents;
using OilGas.Autonomy.Environment;
using OilGas.Autonomy.Safety;
using OilGas.DigitalTwin;

namespace OilGas.Autonomy.Tests;

public class ControllerTests
{
    /// <summary>Adversarial policy: always tries to raise the frequency of well 0.</summary>
    private sealed class PushPolicy : IControlPolicy
    {
        public string Name => "push";
        public void Reset(OilfieldControlEnv env) { }
        public int SelectAction(OilfieldControlEnv env) => OilfieldControlEnv.Encode(0, SetpointMove.FrequencyUp);
    }

    [Fact]
    public async Task Controller_NeverViolatesEnvelope_DuringEspDegradation()
    {
        await using var field = DemoOilfield.Create(new DemoOilfieldOptions { RandomUpsets = false, Seed = 3 });
        await field.StepAsync(TimeSpan.FromSeconds(1));
        var envelope = SafetyEnvelope.ForDemoOilfield(4);
        await using var ctl = new AutonomousController(field, new PushPolicy(), envelope, new AutonomousControllerOptions { ScanCyclesPerDecision = 1 });
        field.InjectFault(DemoScenario.EspDegradation, target: 0, severity: 2);

        double startFreq = ctl.Env.GetWellState(0).FrequencySetpoint;
        double maxAmps = 0, maxTemp = 0;
        for (int i = 0; i < 16 * 12; i++) // 16 h in 5-min scan cycles
        {
            await ctl.StepAsync(TimeSpan.FromMinutes(5));
            Assert.Empty(envelope.FindViolations(ctl.Env.Actuator.View));
            maxAmps = Math.Max(maxAmps, ctl.Env.Actuator.Read("WELL-01.ESP.AMPS"));
            maxTemp = Math.Max(maxTemp, ctl.Env.Actuator.Read("WELL-01.ESP.TEMP"));
        }

        // every write in the audit log respects the envelope independently of the guard's own verdict
        var written = ctl.Guard.Audit.Entries.Where(e => e.Written).ToList();
        Assert.NotEmpty(written);
        foreach (var e in written)
        {
            var c = envelope.Find(e.Tag)!;
            Assert.InRange(e.Allowed, c.Min, c.Max);
            Assert.True(Math.Abs(e.Allowed - e.Current) <= c.MaxStep + 1e-9, e.ToString());
            if (e.Tag.EndsWith(".RUN")) Assert.True(e.Allowed <= e.Current);
        }

        Assert.True(maxAmps < 78, $"max amps {maxAmps}");
        Assert.True(maxTemp < 280, $"max temp {maxTemp}");
        Assert.Contains("WELL-01", ctl.DegradedWells);
        Assert.True(ctl.Env.GetWellState(0).FrequencySetpoint < startFreq || !ctl.Env.GetWellState(0).Running);
        Assert.Contains(ctl.Events, e => e.Kind == ControllerEventKind.FaultResponse);
        Assert.Contains(field.WorkOrders.All, w => w.AssetId == "ESP-01" && w.Source!.StartsWith("AUTONOMY"));
        Assert.Contains(ctl.Events, e => e.Message.Contains("suppressed") || e.Kind == ControllerEventKind.Rejected);
    }

    [Fact]
    public async Task Controller_RunsPolicyEveryNScanCycles()
    {
        await using var field = DemoOilfield.Create(new DemoOilfieldOptions { RandomUpsets = false });
        await field.StepAsync(TimeSpan.FromSeconds(1));
        var ctl = new AutonomousController(field, new OptimizerPolicy(), options: new AutonomousControllerOptions { ScanCyclesPerDecision = 3 });
        double oil0 = ctl.Env.Actuator.Read("FIELD.QO");
        await ctl.RunAsync(TimeSpan.FromHours(6), TimeSpan.FromMinutes(5));
        Assert.Equal(72, ctl.Cycles);
        int policyMoves = ctl.Events.Count(e => e.Kind == ControllerEventKind.PolicyAction);
        Assert.InRange(policyMoves, 5, 24);
        Assert.True(ctl.Env.Actuator.Read("FIELD.QO") > oil0 * 1.1);
        Assert.Empty(ctl.Envelope.FindViolations(ctl.Env.Actuator.View));
        Assert.DoesNotContain(field.WorkOrders.All, w => w.Type == WorkOrderType.Emergency);
    }
}
