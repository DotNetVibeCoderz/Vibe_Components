namespace OilGas.TwinServer;

/// <summary>How a hosted field gets its data.</summary>
public enum FieldKind : byte
{
    /// <summary>A <see cref="OilGas.DigitalTwin.DemoOilfield"/> stepped in accelerated simulation time.</summary>
    Demo,
    /// <summary>Real (or simulated) SCADA drivers configured in <see cref="FieldOptions.Drivers"/> and <see cref="FieldOptions.Tags"/>, scanned in real time.</summary>
    Drivers,
}

/// <summary>SCADA driver types a <see cref="FieldKind.Drivers"/> field can use.</summary>
public enum DriverType : byte
{
    /// <summary>Modbus TCP (<see cref="DriverOptions.Host"/>, <see cref="DriverOptions.Port"/>; addresses <c>[unit/]area:offset[:type[:order]]</c>).</summary>
    Modbus,
    /// <summary>MQTT 3.1.1 (addresses are topics, or <c>topic#metric</c> for Sparkplug-style JSON).</summary>
    Mqtt,
    /// <summary>OPC UA binary (<see cref="DriverOptions.Endpoint"/> <c>opc.tcp://host:port</c>; addresses are NodeIds).</summary>
    OpcUa,
    /// <summary>The built-in <see cref="OilGas.SCADA.Simulation.SimulatedOilfieldDriver"/> in real time (bench testing without hardware).</summary>
    Simulator,
}

/// <summary>Root options, bound from the <c>TwinServer</c> configuration section.</summary>
public sealed class TwinServerOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "TwinServer";

    /// <summary>Fields to host.</summary>
    public List<FieldOptions> Fields { get; set; } = [];

    /// <summary>Directory for the user store, the audit trail and file historians (relative to the content root).</summary>
    public string DataDirectory { get; set; } = "data";

    /// <summary>Persist the audit trail as JSON lines in <see cref="DataDirectory"/> (<c>audit.jsonl</c>).</summary>
    public bool PersistAudit { get; set; } = true;

    /// <summary>Authentication settings.</summary>
    public TwinAuthOptions Auth { get; set; } = new();

    /// <summary>A field is reported Degraded by the health check when its last tick is older than this.</summary>
    public TimeSpan StaleAfter { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary>Authentication settings.</summary>
public sealed class TwinAuthOptions
{
    /// <summary>
    /// HS256 signing key (at least 32 bytes of text, or <c>base64:</c> + base64). Keep it outside the repository
    /// (environment variable <c>TwinServer__Auth__SigningKey</c> or user secrets). When empty a random per-process key is
    /// generated (tokens are invalidated by a restart).
    /// </summary>
    public string? SigningKey { get; set; }

    /// <summary>Token issuer (<c>iss</c>).</summary>
    public string Issuer { get; set; } = "oilgas-twinhub";

    /// <summary>Token audience (<c>aud</c>).</summary>
    public string Audience { get; set; } = "oilgas-twinhub-api";

    /// <summary>Bearer token lifetime.</summary>
    public TimeSpan TokenLifetime { get; set; } = TimeSpan.FromHours(8);

    /// <summary>HMI cookie lifetime (sliding).</summary>
    public TimeSpan CookieLifetime { get; set; } = TimeSpan.FromHours(8);

    /// <summary>User store file name inside the data directory.</summary>
    public string UsersFile { get; set; } = "users.json";

    /// <summary>Seed the documented demo users (viewer/operator/engineer/admin) when the user store is empty.</summary>
    public bool SeedDemoUsers { get; set; } = true;

    /// <summary>Failed sign-ins before a temporary lockout.</summary>
    public int MaxFailedLogins { get; set; } = 5;

    /// <summary>Lockout duration after <see cref="MaxFailedLogins"/> failures.</summary>
    public TimeSpan LockoutDuration { get; set; } = TimeSpan.FromMinutes(5);
}

/// <summary>One hosted field.</summary>
public sealed class FieldOptions
{
    /// <summary>Unique id used in URLs and hub groups (e.g. <c>alpha</c>).</summary>
    public string Id { get; set; } = "";

    /// <summary>Display name.</summary>
    public string Name { get; set; } = "";

    /// <summary>Data source.</summary>
    public FieldKind Kind { get; set; } = FieldKind.Demo;

    /// <summary>Set false to keep the field configured but not started.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Number of ESP wells (twin graph, envelope and, for demo fields, the simulator).</summary>
    public int WellCount { get; set; } = 4;

    /// <summary>Simulator seed (demo fields).</summary>
    public int Seed { get; set; } = 7;

    /// <summary>Random process upsets in the simulator.</summary>
    public bool RandomUpsets { get; set; } = true;

    /// <summary>Create predictive work orders from anomalies.</summary>
    public bool AutoWorkOrders { get; set; } = true;

    /// <summary>Wall-clock interval between ticks (scan + snapshot publication).</summary>
    public TimeSpan TickInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Simulated time advanced per tick (demo fields).</summary>
    public TimeSpan SimulatedStep { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Simulated history built before the loop starts (demo fields).</summary>
    public TimeSpan WarmUp { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>Use a file-backed historian under the data directory (otherwise in memory).</summary>
    public bool FileHistorian { get; set; }

    /// <summary>Envelope limits overriding <see cref="OilGas.Autonomy.Safety.DemoEnvelopeSettings"/> defaults.</summary>
    public EnvelopeOptions Envelope { get; set; } = new();

    /// <summary>Drivers (for <see cref="FieldKind.Drivers"/>).</summary>
    public List<DriverOptions> Drivers { get; set; } = [];

    /// <summary>Tag map (for <see cref="FieldKind.Drivers"/>). Empty with a <see cref="DriverType.Simulator"/> driver = all simulator tags.</summary>
    public List<TagOptions> Tags { get; set; } = [];
}

/// <summary>Envelope limits (same meaning as <see cref="OilGas.Autonomy.Safety.DemoEnvelopeSettings"/>).</summary>
public sealed class EnvelopeOptions
{
    public double ChokeMin { get; set; } = 20;
    public double ChokeMax { get; set; } = 100;
    public double ChokeMaxStep { get; set; } = 10;
    public double FrequencyMin { get; set; } = 40;
    public double FrequencyMax { get; set; } = 62;
    public double FrequencyMaxStep { get; set; } = 1.5;
    public bool AllowPumpStop { get; set; } = true;
}

/// <summary>A SCADA driver connection.</summary>
public sealed class DriverOptions
{
    /// <summary>Driver name referenced by <see cref="TagOptions.Driver"/>.</summary>
    public string Name { get; set; } = "";
    public DriverType Type { get; set; } = DriverType.Modbus;
    /// <summary>Modbus / MQTT host.</summary>
    public string Host { get; set; } = "127.0.0.1";
    /// <summary>Modbus (502) / MQTT (1883) port; 0 = protocol default.</summary>
    public int Port { get; set; }
    /// <summary>OPC UA endpoint, e.g. <c>opc.tcp://plc:4840</c>.</summary>
    public string? Endpoint { get; set; }
    /// <summary>MQTT user name.</summary>
    public string? Username { get; set; }
    /// <summary>MQTT password (prefer an environment variable over appsettings).</summary>
    public string? Password { get; set; }
}

/// <summary>Mapping of one SCADA tag to a driver address.</summary>
public sealed class TagOptions
{
    /// <summary>Tag name; use the demo naming (<c>WELL-01.WHP</c>, <c>SEP-01.LEVEL</c>…) so the twin graph and KPIs bind.</summary>
    public string Name { get; set; } = "";
    public string Driver { get; set; } = "";
    public string Address { get; set; } = "";
    public string Unit { get; set; } = "";
    public string Description { get; set; } = "";
    public bool Writable { get; set; }
    public TimeSpan? ScanRate { get; set; }
    /// <summary>Raw→EU scaling (all four required to enable).</summary>
    public double? RawLow { get; set; }
    public double? RawHigh { get; set; }
    public double? EuLow { get; set; }
    public double? EuHigh { get; set; }
    public double? LoLo { get; set; }
    public double? Lo { get; set; }
    public double? Hi { get; set; }
    public double? HiHi { get; set; }
    public double Deadband { get; set; }
}
