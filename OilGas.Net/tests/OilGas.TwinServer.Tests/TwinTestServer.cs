using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OilGas.TwinServer;
using OilGas.TwinServer.Hosting;

namespace OilGas.TwinServer.Tests;

/// <summary>
/// Real Kestrel host on a loopback port (Microsoft.AspNetCore.Mvc.Testing is not in Directory.Packages.props) with two
/// fast demo fields: 50 ms ticks, 30 s simulated per tick, no random upsets (deterministic guard decisions).
/// </summary>
public sealed class TwinTestServer : IAsyncDisposable
{
    public const string SigningKey = "unit-test-signing-key-0123456789abcdef-0123456789";
    public static readonly JsonSerializerOptions Json = CreateJson();

    private TwinTestServer(WebApplication app, string dir)
    {
        App = app;
        DataDirectory = dir;
        BaseAddress = new Uri(app.Urls.First());
        Client = new HttpClient { BaseAddress = BaseAddress };
    }

    public WebApplication App { get; }
    public string DataDirectory { get; }
    public Uri BaseAddress { get; }
    public HttpClient Client { get; }
    public FieldRegistry Registry => App.Services.GetRequiredService<FieldRegistry>();
    public AuditTrail Audit => App.Services.GetRequiredService<AuditTrail>();

    private static JsonSerializerOptions CreateJson()
    {
        var j = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        TwinServerExtensions.ConfigureJson(j);
        return j;
    }

    public static async Task<TwinTestServer> StartAsync(Action<TwinServerOptions>? configure = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), "twinhub-tests-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = dir, EnvironmentName = "Testing" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.AddTwinServer(o =>
        {
            o.DataDirectory = dir;
            o.Auth.SigningKey = SigningKey;
            o.Fields =
            [
                Field("alpha", "Alpha Field", 4, 7),
                Field("bravo", "Bravo Field", 3, 11),
            ];
            configure?.Invoke(o);
        });
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapTwinServer();
        await app.StartAsync();
        return new TwinTestServer(app, dir);
    }

    public static FieldOptions Field(string id, string name, int wells, int seed) => new()
    {
        Id = id, Name = name, WellCount = wells, Seed = seed, RandomUpsets = false,
        TickInterval = TimeSpan.FromMilliseconds(50), SimulatedStep = TimeSpan.FromSeconds(30), WarmUp = TimeSpan.FromMinutes(5),
    };

    public async Task<string> TokenAsync(string user, string password)
    {
        var r = await Client.PostAsJsonAsync("/api/auth/token", new { userName = user, password });
        r.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("accessToken").GetString()!;
    }

    public async Task<HttpClient> ClientForAsync(string role)
    {
        var (user, pw) = role switch
        {
            "viewer" => ("viewer", "Viewer#2026"),
            "operator" => ("operator", "Operator#2026"),
            "engineer" => ("engineer", "Engineer#2026"),
            _ => ("admin", "Admin#2026"),
        };
        var token = await TokenAsync(user, pw);
        var c = new HttpClient { BaseAddress = BaseAddress };
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return c;
    }

    public async Task WaitForFieldsAsync(long ticks = 2)
    {
        foreach (var f in Registry.Fields) await f.WaitForTicksAsync(ticks, TimeSpan.FromSeconds(60));
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await App.StopAsync();
        await App.DisposeAsync();
        try { Directory.Delete(DataDirectory, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>One shared server for the read-mostly API tests.</summary>
public sealed class TwinServerFixture : IAsyncLifetime
{
    public TwinTestServer Server { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        Server = await TwinTestServer.StartAsync();
        await Server.WaitForFieldsAsync();
    }

    public async Task DisposeAsync() => await Server.DisposeAsync();
}
