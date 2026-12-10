using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using OilGas.SCADA;
using OilGas.TwinServer.Hosting;

namespace OilGas.TwinServer.Tests;

public sealed class TwinApiTests(TwinServerFixture fx) : IClassFixture<TwinServerFixture>
{
    private TwinTestServer S => fx.Server;

    private static async Task<JsonElement> JsonOf(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync();
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    // ------------------------------------------------------------------ authentication & roles

    [Fact]
    public async Task Token_IsIssuedForValidCredentials_AndRefusedForBadPassword()
    {
        var ok = await S.Client.PostAsJsonAsync("/api/auth/token", new { userName = "operator", password = "Operator#2026" });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var body = await JsonOf(ok);
        Assert.Equal("Operator", body.GetProperty("role").GetString());
        Assert.Equal(3, body.GetProperty("accessToken").GetString()!.Split('.').Length);

        var bad = await S.Client.PostAsJsonAsync("/api/auth/token", new { userName = "operator", password = "wrong-password" });
        Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);
    }

    [Fact]
    public async Task Api_WithoutToken_Returns401_AndTamperedTokenIsRejected()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await S.Client.GetAsync("/api/fields")).StatusCode);
        var token = await S.TokenAsync("admin", "Admin#2026");
        var parts = token.Split('.');
        // forge the role claim: the signature no longer matches
        var payload = Encoding.UTF8.GetString(Convert.FromBase64String(parts[1].Replace('-', '+').Replace('_', '/').PadRight((parts[1].Length + 3) / 4 * 4, '=')));
        var forged = Convert.ToBase64String(Encoding.UTF8.GetBytes(payload.Replace("\"Admin\"", "\"Admin\" "))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        using var c = new HttpClient { BaseAddress = S.BaseAddress };
        c.DefaultRequestHeaders.Authorization = new("Bearer", $"{parts[0]}.{forged}.{parts[2]}");
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/fields")).StatusCode);
    }

    [Fact]
    public async Task Me_ReportsRole()
    {
        using var c = await S.ClientForAsync("engineer");
        var me = await JsonOf(await c.GetAsync("/api/me"));
        Assert.Equal("engineer", me.GetProperty("name").GetString());
        Assert.Equal("Engineer", me.GetProperty("role").GetString());
    }

    [Theory]
    [InlineData("viewer", "POST", "/api/fields/alpha/setpoints", HttpStatusCode.Forbidden)]
    [InlineData("viewer", "POST", "/api/fields/alpha/alarms/ack-all", HttpStatusCode.Forbidden)]
    [InlineData("viewer", "GET", "/api/audit", HttpStatusCode.Forbidden)]
    [InlineData("operator", "GET", "/api/audit", HttpStatusCode.Forbidden)]
    [InlineData("operator", "PUT", "/api/fields/alpha/autonomy", HttpStatusCode.Forbidden)]
    [InlineData("engineer", "POST", "/api/fields/alpha/faults", HttpStatusCode.Forbidden)]
    [InlineData("engineer", "GET", "/api/users", HttpStatusCode.Forbidden)]
    [InlineData("engineer", "GET", "/api/audit", HttpStatusCode.OK)]
    [InlineData("admin", "GET", "/api/users", HttpStatusCode.OK)]
    [InlineData("viewer", "GET", "/api/fields/alpha/snapshot", HttpStatusCode.OK)]
    public async Task Policies_EnforceRoleMatrix(string role, string method, string path, HttpStatusCode expected)
    {
        using var c = await S.ClientForAsync(role);
        using var req = new HttpRequestMessage(new HttpMethod(method), path);
        if (method != "GET") req.Content = JsonContent.Create(new { tag = "WELL-01.CHOKE_SP", value = 50, mode = "Advisory", scenario = "PipelineLeak" });
        var r = await c.SendAsync(req);
        Assert.Equal(expected, r.StatusCode);
    }

    // ------------------------------------------------------------------ fields

    [Fact]
    public async Task TwoFields_RunConcurrently_AndSnapshotsAdvance()
    {
        using var c = await S.ClientForAsync("viewer");
        var list = await JsonOf(await c.GetAsync("/api/fields"));
        Assert.Equal(2, list.GetArrayLength());
        Assert.All(list.EnumerateArray(), f => Assert.Equal("Running", f.GetProperty("status").GetString()));

        var a1 = await JsonOf(await c.GetAsync("/api/fields/alpha/snapshot"));
        var b1 = await JsonOf(await c.GetAsync("/api/fields/bravo/snapshot"));
        Assert.Equal(4, a1.GetProperty("wells").GetArrayLength());
        Assert.Equal(3, b1.GetProperty("wells").GetArrayLength());
        Assert.Contains(a1.GetProperty("kpis").EnumerateArray(), k => k.GetProperty("name").GetString() == "Oil rate" && k.GetProperty("value").GetDouble() > 0);

        long ta = a1.GetProperty("tick").GetInt64(), tb = b1.GetProperty("tick").GetInt64();
        foreach (var f in S.Registry.Fields) await f.WaitForTicksAsync(f.Tick + 3, TimeSpan.FromSeconds(30));
        var a2 = await JsonOf(await c.GetAsync("/api/fields/alpha/snapshot"));
        var b2 = await JsonOf(await c.GetAsync("/api/fields/bravo/snapshot"));
        Assert.True(a2.GetProperty("tick").GetInt64() > ta);
        Assert.True(b2.GetProperty("tick").GetInt64() > tb);
        Assert.True(a2.GetProperty("time").GetDateTime() > a1.GetProperty("time").GetDateTime(), "alpha simulation time advances");
        Assert.True(b2.GetProperty("time").GetDateTime() > b1.GetProperty("time").GetDateTime(), "bravo simulation time advances");
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/fields/nope/snapshot")).StatusCode);
    }

    [Fact]
    public async Task TagHistory_ReturnsPlotAndAggregates()
    {
        using var c = await S.ClientForAsync("viewer");
        // a noisy tag: FIELD.QO declines almost linearly, so swinging-door compression archives very few points
        var plot = await JsonOf(await c.GetAsync("/api/fields/alpha/tags/WELL-01.WHP/history?pixels=100"));
        Assert.True(plot.GetProperty("samples").GetArrayLength() > 2, plot.ToString()[..Math.Min(600, plot.ToString().Length)]);
        Assert.Equal("psi", plot.GetProperty("unit").GetString());
        var agg = await JsonOf(await c.GetAsync("/api/fields/alpha/tags/FIELD.QO/history?aggregate=Average&intervalSeconds=300"));
        Assert.StartsWith("Average", agg.GetProperty("mode").GetString());
        Assert.True(agg.GetProperty("samples").GetArrayLength() >= 1, agg.ToString()[..Math.Min(600, agg.ToString().Length)]);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/fields/alpha/tags/NO.SUCH/history")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/fields/alpha/tags/FIELD.QO/history?aggregate=Bogus")).StatusCode);
    }

    // ------------------------------------------------------------------ set-points

    private double CurrentChoke(string field = "alpha") => S.Registry.Find(field)!.Runtime.Tags.Get("WELL-01.CHOKE_SP").Current.Value;

    [Fact]
    public async Task Setpoint_InsideEnvelope_IsAcceptedWrittenAndAudited()
    {
        using var c = await S.ClientForAsync("operator");
        double target = Math.Round(CurrentChoke() - 4, 1);
        var r = await c.PostAsJsonAsync("/api/fields/alpha/setpoints", new { tag = "WELL-01.CHOKE_SP", value = target, reason = "test trim" });
        var body = await JsonOf(r);
        Assert.True(r.IsSuccessStatusCode, body.ToString());
        Assert.Equal("Accepted", body.GetProperty("verdict").GetString());
        Assert.True(body.GetProperty("written").GetBoolean());
        Assert.Equal("operator", body.GetProperty("user").GetString());

        var f = S.Registry.Find("alpha")!;
        await f.WaitForTicksAsync(f.Tick + 2, TimeSpan.FromSeconds(20));
        Assert.Equal(target, CurrentChoke(), 3);
        Assert.Contains(S.Audit.Query("alpha", "setpoint.write"), a => a.User == "operator" && a.Target == "WELL-01.CHOKE_SP" && a.Success);
    }

    [Fact]
    public async Task Setpoint_OutsideEnvelope_IsRejectedWith422AndReasons()
    {
        using var c = await S.ClientForAsync("operator");
        double before = CurrentChoke("bravo");
        var r = await c.PostAsJsonAsync("/api/fields/bravo/setpoints", new { tag = "WELL-01.CHOKE_SP", value = 150.0 });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, r.StatusCode);
        var body = await JsonOf(r);
        Assert.Equal("Rejected", body.GetProperty("verdict").GetString());
        Assert.False(body.GetProperty("written").GetBoolean());
        Assert.Contains(body.GetProperty("reasons").EnumerateArray(), x => x.GetString()!.Contains("outside limits"));

        var noConstraint = await c.PostAsJsonAsync("/api/fields/bravo/setpoints", new { tag = "SEP-01.LEVEL", value = 50.0 });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noConstraint.StatusCode);

        // clamp mode needs Engineer
        var clamp = await c.PostAsJsonAsync("/api/fields/bravo/setpoints", new { tag = "WELL-01.CHOKE_SP", value = 150.0, mode = "Clamp" });
        Assert.Equal(HttpStatusCode.Forbidden, clamp.StatusCode);
        Assert.Equal(before, CurrentChoke("bravo"), 6);
        Assert.Contains(S.Audit.Query("bravo", "setpoint.write"), a => a.User == "operator" && !a.Success && a.Detail.Contains("outside limits"));
    }

    [Fact]
    public async Task Envelope_ChangesNeedEngineer_AndAreAudited()
    {
        using var op = await S.ClientForAsync("operator");
        using var eng = await S.ClientForAsync("engineer");
        var body = new { min = 25.0, max = 90.0, maxStep = 8.0 };
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PutAsJsonAsync("/api/fields/bravo/envelope/constraints/WELL-03.CHOKE_SP", body)).StatusCode);
        var r = await eng.PutAsJsonAsync("/api/fields/bravo/envelope/constraints/WELL-03.CHOKE_SP", body);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(90.0, (await JsonOf(r)).GetProperty("max").GetDouble());
        Assert.Equal(HttpStatusCode.BadRequest, (await eng.PutAsJsonAsync("/api/fields/bravo/envelope/constraints/WELL-03.CHOKE_SP", new { max = 400.0 })).StatusCode);
        Assert.Contains(S.Audit.Query("bravo", "envelope.update"), a => a.User == "engineer");
    }

    // ------------------------------------------------------------------ alarms

    [Fact]
    public async Task AlarmAcknowledge_IsRecordedWithUser()
    {
        var f = S.Registry.Find("alpha")!;
        f.Runtime.Alarms.EvaluateDiscrete("TEST.TRIP", true, f.Runtime.Now, AlarmPriority.High);
        var alarm = f.Runtime.Alarms.Find("TEST.TRIP", AlarmType.Discrete)!;
        Assert.Equal(AlarmState.ActiveUnacked, alarm.State);
        var url = $"/api/fields/alpha/alarms/{Uri.EscapeDataString(alarm.Id)}/ack";

        using var viewer = await S.ClientForAsync("viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsync(url, null)).StatusCode);

        using var op = await S.ClientForAsync("operator");
        var r = await op.PostAsync(url, null);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(AlarmState.ActiveAcked, alarm.State);
        Assert.Equal("operator", alarm.AcknowledgedBy);
        Assert.Contains(S.Audit.Query("alpha", "alarm.ack"), a => a.User == "operator" && a.Target == alarm.Id && a.Success);
        Assert.Equal(HttpStatusCode.Conflict, (await op.PostAsync(url, null)).StatusCode);

        var shelve = await op.PostAsJsonAsync($"/api/fields/alpha/alarms/{Uri.EscapeDataString(alarm.Id)}/shelve", new { minutes = 30, reason = "instrument check" });
        Assert.Equal(HttpStatusCode.OK, shelve.StatusCode);
        Assert.Equal(AlarmState.Shelved, alarm.State);
        f.Runtime.Alarms.Unshelve(alarm.Id);
        f.Runtime.Alarms.EvaluateDiscrete("TEST.TRIP", false, f.Runtime.Now);
    }

    [Fact]
    public async Task AuditTrail_IsQueryableByEngineer_AndPersisted()
    {
        using var op = await S.ClientForAsync("operator");
        await op.PostAsync("/api/fields/alpha/alarms/ack-all", null);
        using var eng = await S.ClientForAsync("engineer");
        var audit = await JsonOf(await eng.GetAsync("/api/audit?field=alpha&action=alarm&take=50"));
        Assert.Contains(audit.EnumerateArray(), a => a.GetProperty("action").GetString() == "alarm.ack-all" && a.GetProperty("user").GetString() == "operator");
        var file = Path.Combine(S.DataDirectory, "audit.jsonl");
        Assert.True(File.Exists(file));
        Assert.Contains("alarm.ack-all", await File.ReadAllTextAsync(file));
    }

    // ------------------------------------------------------------------ admin, health, discovery

    [Fact]
    public async Task FaultInjection_IsAdminOnly_AndShowsInSnapshot()
    {
        using var admin = await S.ClientForAsync("admin");
        var r = await admin.PostAsJsonAsync("/api/fields/bravo/faults", new { scenario = "EspDegradation", target = 1, severity = 1.0 });
        Assert.Equal(HttpStatusCode.Accepted, r.StatusCode);
        var f = S.Registry.Find("bravo")!;
        await f.WaitForTicksAsync(f.Tick + 2, TimeSpan.FromSeconds(20));
        Assert.Contains(f.Latest!.ActiveFaults, x => x.Contains("EspDegradation"));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync("/api/fields/bravo/faults")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/fields/bravo/faults", new { scenario = "Meteor" })).StatusCode);
        Assert.Contains(S.Audit.Query("bravo", "fault."), a => a.User == "admin");
    }

    [Fact]
    public async Task Health_IsAnonymousAndHealthy()
    {
        var r = await S.Client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var h = await JsonOf(r);
        Assert.Equal("Healthy", h.GetProperty("status").GetString());
        var data = h.GetProperty("checks").GetProperty("fields").GetProperty("data");
        Assert.StartsWith("Running", data.GetProperty("alpha").GetString());
        Assert.StartsWith("Running", data.GetProperty("bravo").GetString());
        Assert.Equal(HttpStatusCode.OK, (await S.Client.GetAsync("/health/live")).StatusCode);
    }

    [Fact]
    public async Task OpenApi_ListsEndpointsWithPolicies()
    {
        var doc = await JsonOf(await S.Client.GetAsync("/openapi/v1.json"));
        var paths = doc.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/fields/{id}/setpoints", out var sp));
        Assert.Equal("twin.operate", sp.GetProperty("post").GetProperty("x-policy").GetString());
        Assert.True(paths.TryGetProperty("/api/auth/token", out _));
    }

    [Fact]
    public async Task UserAdmin_CreateLoginDisable()
    {
        using var admin = await S.ClientForAsync("admin");
        var create = await admin.PostAsJsonAsync("/api/users", new { userName = "night.shift", password = "Night#Shift1", role = "Operator" });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        using var ns = new HttpClient { BaseAddress = S.BaseAddress };
        ns.DefaultRequestHeaders.Authorization = new("Bearer", await S.TokenAsync("night.shift", "Night#Shift1"));
        Assert.Equal(HttpStatusCode.OK, (await ns.GetAsync("/api/fields")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/users/night.shift", new { disabled = true })).StatusCode);
        // the existing token stops working as soon as the user is disabled
        Assert.Equal(HttpStatusCode.Unauthorized, (await ns.GetAsync("/api/fields")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync("/api/users/night.shift")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync("/api/users/admin")).StatusCode);
    }

    // ------------------------------------------------------------------ SignalR hub (raw WebSocket, JSON protocol)

    [Fact]
    public async Task Hub_StreamsSnapshotsToJoinedGroup_AndRequiresAuth()
    {
        var token = await S.TokenAsync("viewer", "Viewer#2026");
        var wsBase = new UriBuilder(S.BaseAddress) { Scheme = "ws", Path = "/hubs/twin" };

        using (var anon = new ClientWebSocket())
            await Assert.ThrowsAnyAsync<WebSocketException>(() => anon.ConnectAsync(wsBase.Uri, CancellationToken.None));

        wsBase.Query = "access_token=" + Uri.EscapeDataString(token);
        using var ws = new ClientWebSocket();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await ws.ConnectAsync(wsBase.Uri, cts.Token);
        await Send(ws, """{"protocol":"json","version":1}""", cts.Token);
        var handshake = await Receive(ws, cts.Token);
        Assert.Equal("{}", handshake[0]);

        await Send(ws, """{"type":1,"invocationId":"1","target":"JoinField","arguments":["alpha"]}""", cts.Token);
        bool completed = false, snapshot = false;
        while (!(completed && snapshot))
        {
            foreach (var m in await Receive(ws, cts.Token))
            {
                using var d = JsonDocument.Parse(m);
                var type = d.RootElement.GetProperty("type").GetInt32();
                if (type == 3)
                {
                    Assert.False(d.RootElement.TryGetProperty("error", out _), m);
                    Assert.Equal("alpha", d.RootElement.GetProperty("result").GetProperty("fieldId").GetString());
                    completed = true;
                }
                else if (type == 1 && d.RootElement.GetProperty("target").GetString() == "snapshot")
                {
                    Assert.Equal("alpha", d.RootElement.GetProperty("arguments")[0].GetProperty("fieldId").GetString());
                    snapshot = true;
                }
            }
        }

        // a Viewer cannot acknowledge through the hub either
        await Send(ws, """{"type":1,"invocationId":"2","target":"AcknowledgeAlarm","arguments":["alpha","x#Hi"]}""", cts.Token);
        string? error = null;
        while (error is null)
            foreach (var m in await Receive(ws, cts.Token))
            {
                using var d = JsonDocument.Parse(m);
                if (d.RootElement.GetProperty("type").GetInt32() == 3 && d.RootElement.GetProperty("invocationId").GetString() == "2")
                    error = d.RootElement.TryGetProperty("error", out var e) ? e.GetString() : "no error";
            }
        Assert.Contains("unauthorized", error, StringComparison.OrdinalIgnoreCase);
        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
    }

    private static Task Send(ClientWebSocket ws, string json, CancellationToken ct) =>
        ws.SendAsync(Encoding.UTF8.GetBytes(json + "\u001e"), WebSocketMessageType.Text, true, ct);

    private static async Task<List<string>> Receive(ClientWebSocket ws, CancellationToken ct)
    {
        var buf = new byte[64 * 1024];
        var sb = new StringBuilder();
        while (true)
        {
            var r = await ws.ReceiveAsync(buf, ct);
            sb.Append(Encoding.UTF8.GetString(buf, 0, r.Count));
            if (r.EndOfMessage && sb.ToString().EndsWith('\u001e')) break;
        }
        return [.. sb.ToString().Split('\u001e', StringSplitOptions.RemoveEmptyEntries)];
    }
}

public sealed class FieldLifecycleTests
{
    [Fact]
    public async Task StopAndStart_ChangeStatusAndHealth()
    {
        await using var s = await TwinTestServer.StartAsync();
        await s.WaitForFieldsAsync();
        using var admin = await s.ClientForAsync("admin");
        var stop = await admin.PostAsync("/api/fields/bravo/stop", null);
        Assert.Equal(HttpStatusCode.OK, stop.StatusCode);
        var bravo = s.Registry.Find("bravo")!;
        Assert.Equal(FieldStatus.Stopped, bravo.Status);
        long tick = bravo.Tick;
        await Task.Delay(300);
        Assert.Equal(tick, bravo.Tick);

        var h = JsonDocument.Parse(await (await s.Client.GetAsync("/health")).Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("Degraded", h.GetProperty("status").GetString());

        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync("/api/fields/bravo/start", null)).StatusCode);
        await bravo.WaitForTicksAsync(tick + 2, TimeSpan.FromSeconds(30));
        Assert.Equal(FieldStatus.Running, bravo.Status);
        Assert.Contains(s.Audit.Query("bravo", "field."), a => a.Action == "field.stop" && a.User == "admin");
    }

    [Fact]
    public async Task DriverField_WithSimulatorDriver_ScansInRealTime()
    {
        await using var s = await TwinTestServer.StartAsync(o => o.Fields =
        [
            new FieldOptions
            {
                Id = "bench", Name = "Bench", Kind = FieldKind.Drivers, WellCount = 2, RandomUpsets = false,
                TickInterval = TimeSpan.FromMilliseconds(100),
                Drivers = [new DriverOptions { Name = "SIM", Type = DriverType.Simulator }],
            },
        ]);
        var f = s.Registry.Find("bench")!;
        await f.WaitForTicksAsync(5, TimeSpan.FromSeconds(30));
        Assert.Equal(FieldStatus.Running, f.Status);
        Assert.True(f.Runtime.Scanner.Statistics.Scans > 0);
        Assert.Equal(2, f.Latest!.Wells.Count);
        Assert.True(f.Latest.Kpis.First(k => k.Name == "Oil rate").Value > 0);
    }

    [Fact]
    public async Task DriverField_UnreachableModbus_StaysUpWithBadQuality()
    {
        await using var s = await TwinTestServer.StartAsync(o => o.Fields =
        [
            new FieldOptions
            {
                Id = "plc", Kind = FieldKind.Drivers, WellCount = 1, TickInterval = TimeSpan.FromMilliseconds(100),
                Drivers = [new DriverOptions { Name = "PLC", Type = DriverType.Modbus, Host = "127.0.0.1", Port = 1 }],
                Tags = [new TagOptions { Name = "WELL-01.WHP", Driver = "PLC", Address = "1/hr:0:float32", Unit = "psi", Hi = 1500 }],
            },
        ]);
        var f = s.Registry.Find("plc")!;
        await f.WaitForTicksAsync(3, TimeSpan.FromSeconds(30));
        Assert.Equal(FieldStatus.Running, f.Status);
        // fail-safe: no data → set-point writes are rejected by the guard
        var d = await f.WriteSetpointAsync(new Security.TwinActor("op", Security.TwinRole.Operator), "WELL-01.CHOKE_SP", 50);
        Assert.False(d.Allowed);
    }
}
