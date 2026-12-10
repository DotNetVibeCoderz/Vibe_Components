using OilGas.Autonomy.Safety;
using OilGas.SCADA;

namespace OilGas.Autonomy.Tests;

public class SafetyEnvelopeTests
{
    private static (ActionGuard Guard, DictionaryProcessView View) Setup(Action<SafetyEnvelope>? configure = null)
    {
        var env = SafetyEnvelope.ForDemoOilfield(2);
        configure?.Invoke(env);
        var view = new DictionaryProcessView();
        foreach (var w in new[] { "WELL-01", "WELL-02" })
            view.Set($"{w}.CHOKE_SP", 50).Set($"{w}.ESP.FREQ_SP", 55).Set($"{w}.RUN", 1)
                .Set($"{w}.ESP.AMPS", 55).Set($"{w}.ESP.TEMP", 205).Set($"{w}.ESP.VIB", 1.6).Set($"{w}.ESP.PIP", 1300).Set($"{w}.WHP", 300);
        return (new ActionGuard(env), view);
    }

    private static ProposedAction A(string tag, double v) => new(tag, v, "test");

    [Fact]
    public void Clamp_AppliesLimitsAndRateLimit()
    {
        var (g, v) = Setup();
        var d = g.Clamp(A("WELL-01.CHOKE_SP", 130), v);
        Assert.Equal(GuardVerdict.Clamped, d.Verdict);
        Assert.Equal(60, d.Value, 9); // limit 100, then ±10 per action from 50
        var f = g.Clamp(A("WELL-01.ESP.FREQ_SP", 20), v);
        Assert.Equal(53.5, f.Value, 9); // rate-limited decrease
        var ok = g.Clamp(A("WELL-01.ESP.FREQ_SP", 56), v);
        Assert.Equal(GuardVerdict.Accepted, ok.Verdict);
        Assert.Equal(56, ok.Value, 9);
    }

    [Fact]
    public void Check_RejectsOutOfLimitsAndOverRate()
    {
        var (g, v) = Setup();
        Assert.Equal(GuardVerdict.Rejected, g.Check(A("WELL-01.CHOKE_SP", 105), v).Verdict);
        Assert.Equal(GuardVerdict.Rejected, g.Check(A("WELL-01.CHOKE_SP", 65), v).Verdict);
        Assert.Equal(GuardVerdict.Accepted, g.Check(A("WELL-01.CHOKE_SP", 58), v).Verdict);
    }

    [Fact]
    public void FailSafe_UnknownTagMonitoredTagBadDataAndNaN()
    {
        var (g, v) = Setup();
        Assert.False(g.Clamp(A("COMP-01.RUN", 0), v).Allowed);            // no constraint
        Assert.False(g.Clamp(A("WELL-01.ESP.AMPS", 50), v).Allowed);      // monitored, not writable
        Assert.False(g.Clamp(A("WELL-01.CHOKE_SP", double.NaN), v).Allowed);
        v.Remove("WELL-01.CHOKE_SP");
        Assert.Contains("unavailable", g.Clamp(A("WELL-01.CHOKE_SP", 55), v).ReasonText);
    }

    [Fact]
    public void Interlocks_BlockIncreaseButAllowDecrease()
    {
        var (g, v) = Setup();
        v.Set("WELL-01.ESP.AMPS", 72);
        var up = g.Clamp(A("WELL-01.ESP.FREQ_SP", 56), v);
        Assert.Equal(GuardVerdict.Rejected, up.Verdict);
        Assert.Contains("current high", up.ReasonText);
        Assert.False(g.Clamp(A("WELL-01.CHOKE_SP", 55), v).Allowed); // opening the choke loads the ESP too
        Assert.True(g.Clamp(A("WELL-01.ESP.FREQ_SP", 54), v).Allowed);
        Assert.True(g.Clamp(A("WELL-02.ESP.FREQ_SP", 56), v).Allowed); // other well unaffected

        v.Set("WELL-01.ESP.AMPS", 55).Set("WELL-01.ESP.TEMP", 240);
        Assert.False(g.Clamp(A("WELL-01.ESP.FREQ_SP", 56), v).Allowed);
        v.Set("WELL-01.ESP.TEMP", 205).Set("WELL-01.ESP.PIP", 450);
        Assert.False(g.Clamp(A("WELL-01.ESP.FREQ_SP", 56), v).Allowed);
        v.Set("WELL-01.ESP.PIP", 1300).Remove("WELL-01.ESP.VIB");      // unreadable monitored tag trips (fail-safe)
        Assert.Contains("unreadable", g.Clamp(A("WELL-01.ESP.FREQ_SP", 56), v).ReasonText);
    }

    [Fact]
    public void AlarmLockout_HighPriorityOnAsset()
    {
        var (g, v) = Setup();
        v.RaiseAlarm("WELL-01.ESP.TEMP", AlarmPriority.Medium);
        Assert.True(g.Clamp(A("WELL-01.CHOKE_SP", 55), v).Allowed); // medium does not lock out
        v.RaiseAlarm("WELL-01.ESP.TEMP", AlarmPriority.High);
        var d = g.Clamp(A("WELL-01.CHOKE_SP", 55), v);
        Assert.False(d.Allowed);
        Assert.Contains("alarm lockout", d.ReasonText);
        Assert.False(g.Clamp(A("WELL-01.CHOKE_SP", 45), v).Allowed); // choke has no safe direction
        Assert.True(g.Clamp(A("WELL-01.ESP.FREQ_SP", 54), v).Allowed); // safe direction permitted by the demo preset
        Assert.True(g.Clamp(A("WELL-02.CHOKE_SP", 55), v).Allowed);  // other asset unaffected

        var (strict, sv) = Setup(e => e.AllowSafeDirectionUnderAlarm = false);
        sv.RaiseAlarm("WELL-01.ESP.TEMP", AlarmPriority.Critical);
        Assert.False(strict.Clamp(A("WELL-01.ESP.FREQ_SP", 54), sv).Allowed);
    }

    [Fact]
    public void OverridePermissiveAndRunDirection()
    {
        var (g, v) = Setup();
        g.Envelope.SetManualOverride("WELL-02", "operator on site");
        Assert.Contains("manual override", g.Clamp(A("WELL-02.CHOKE_SP", 55), v).ReasonText);
        Assert.True(g.Clamp(A("WELL-01.CHOKE_SP", 55), v).Allowed);
        g.Envelope.ClearManualOverride("WELL-02");
        Assert.True(g.Clamp(A("WELL-02.CHOKE_SP", 55), v).Allowed);

        Assert.True(g.Clamp(A("WELL-01.RUN", 0), v).Allowed);  // automation may stop a pump
        v.Set("WELL-01.RUN", 0);
        Assert.False(g.Clamp(A("WELL-01.RUN", 1), v).Allowed); // but never start one

        g.Envelope.Permissive = false;
        Assert.False(g.Clamp(A("WELL-01.CHOKE_SP", 55), v).Allowed);
    }

    [Fact]
    public void Apply_WritesAndAudits_ProposedVsApplied()
    {
        var (g, v) = Setup(e => e.Add(new SafetyConstraint("WELL-01.CHOKE_SP") { Min = 20, Max = 100, MaxStep = 10, MinWriteInterval = TimeSpan.FromMinutes(5) }));
        var writes = new List<(string, double)>();
        var d = g.Apply(A("WELL-01.CHOKE_SP", 90), v, (t, x) => writes.Add((t, x)));
        Assert.Equal(GuardVerdict.Clamped, d.Verdict);
        Assert.Equal(("WELL-01.CHOKE_SP", 60.0), Assert.Single(writes));
        var e = g.Audit.Entries[^1];
        Assert.Equal(90, e.Proposed);
        Assert.Equal(60, e.Allowed);
        Assert.True(e.Written);
        Assert.Contains("rate-limited", e.Reasons);

        // rate limit uses the guard's own last write until the scan catches up; min write interval applies
        var again = g.Apply(A("WELL-01.CHOKE_SP", 65), v, (t, x) => writes.Add((t, x)));
        Assert.False(again.Allowed);
        Assert.Contains("minimum write interval", again.ReasonText);
        v.Now = v.Now.AddMinutes(10);
        v.Set("WELL-01.CHOKE_SP", 60);
        Assert.True(g.Apply(A("WELL-01.CHOKE_SP", 65), v, (t, x) => writes.Add((t, x))).Allowed);

        // a failing write becomes a rejection
        v.Now = v.Now.AddMinutes(10);
        var failed = g.Apply(A("WELL-01.CHOKE_SP", 70), v, (_, _) => throw new InvalidOperationException("comms down"));
        Assert.False(failed.Allowed);
        Assert.False(g.Audit.Entries[^1].Written);
    }

    [Fact]
    public void FindViolations_ReportsProcessLimits()
    {
        var (g, v) = Setup();
        Assert.Empty(g.Envelope.FindViolations(v));
        v.Set("WELL-02.ESP.AMPS", 80).Set("WELL-01.ESP.PIP", 200);
        var vs = g.Envelope.FindViolations(v);
        Assert.Equal(2, vs.Count);
        Assert.Contains(vs, x => x.Tag == "WELL-02.ESP.AMPS");
    }
}
