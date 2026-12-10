namespace OilGas.Core;

/// <summary>Product and attribution information for OilGas.Net.</summary>
public static class OilGasInfo
{
    public const string Name = "OilGas.Net";
    public const string Tagline = "Unified Open Platform for Upstream, Midstream, Downstream & Digital Oilfield on .NET 10 + Rust";
    public const string Author = "Gravicode Studios";
    public const string Lead = "Kang Fadhil";
    public const string CreditEn = "Made by Gravicode Studios, led by Kang Fadhil";
    public const string CreditId = "Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil";

    /// <summary>Assembly version of OilGas.Core.</summary>
    public static string Version => typeof(OilGasInfo).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
}
