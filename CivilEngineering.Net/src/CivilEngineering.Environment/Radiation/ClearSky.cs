using CivilEngineering.Environment.Solar;

namespace CivilEngineering.Environment.Radiation;

/// <summary>Climate types for Hottel's clear-sky correction factors (Duffie &amp; Beckman Table 2.8.1).</summary>
public enum HottelClimate
{
    /// <summary>Tropical (r₀ = 0.95, r₁ = 0.98, r_k = 1.02).</summary>
    Tropical,
    /// <summary>Mid-latitude summer (0.97, 0.99, 1.02).</summary>
    MidlatitudeSummer,
    /// <summary>Subarctic summer (0.99, 0.99, 1.01).</summary>
    SubarcticSummer,
    /// <summary>Mid-latitude winter (1.03, 1.01, 1.00).</summary>
    MidlatitudeWinter,
}

/// <summary>Clear-sky irradiance models.</summary>
public static class ClearSky
{
    private const double Deg = Math.PI / 180.0;

    /// <summary>
    /// ASHRAE clear-sky model (ASHRAE Handbook—Fundamentals 2013, ch. 14, eqs. 15–19):
    /// E_b = E₀ exp(−τ_b m^ab), E_d = E₀ exp(−τ_d m^ad) with the air-mass exponents ab, ad from τ_b, τ_d.
    /// The pseudo-optical depths τ_b, τ_d are tabulated monthly per station in the Handbook's
    /// climatic design data (e.g. Jakarta: τ_b ≈ 0.6–0.7, τ_d ≈ 1.9–2.3).
    /// </summary>
    /// <param name="sun">Sun position.</param>
    /// <param name="dayOfYear">Day of year (1…366).</param>
    /// <param name="tauB">Beam pseudo-optical depth τ_b (dimensionless).</param>
    /// <param name="tauD">Diffuse pseudo-optical depth τ_d (dimensionless).</param>
    /// <returns>DNI, DHI and GHI in W/m².</returns>
    public static Irradiance Ashrae(SolarPosition sun, int dayOfYear, double tauB, double tauD)
    {
        SolarRadiation.ValidateDay(dayOfYear);
        if (!(tauB > 0) || !(tauD > 0)) throw new ArgumentOutOfRangeException(nameof(tauB), "Optical depths must be positive.");
        if (!sun.IsAboveHorizon) return Irradiance.Zero;
        double e0 = SolarRadiation.SolarConstant * (1 + 0.033 * Math.Cos(2 * Math.PI * (dayOfYear - 3) / 365.0));
        double m = SolarRadiation.AirMass(sun.Zenith);
        double ab = 1.454 - 0.406 * tauB - 0.268 * tauD + 0.021 * tauB * tauD;
        double ad = 0.507 + 0.205 * tauB - 0.080 * tauD - 0.190 * tauB * tauD;
        double eb = e0 * Math.Exp(-tauB * Math.Pow(m, ab));
        double ed = e0 * Math.Exp(-tauD * Math.Pow(m, ad));
        double cosZ = Math.Cos(sun.Zenith * Deg);
        return new Irradiance(eb, ed, eb * cosZ + ed);
    }

    /// <summary>
    /// Hottel (1976) beam transmittance τ_b = a₀ + a₁ exp(−k / cos θ_z) of a clear 23 km-visibility
    /// atmosphere (Duffie &amp; Beckman eq. 2.8.1).
    /// </summary>
    /// <param name="zenithDeg">Solar zenith angle in degrees.</param>
    /// <param name="altitudeKm">Site altitude in km (valid below 2.5 km).</param>
    /// <param name="climate">Climate correction type.</param>
    public static double HottelBeamTransmittance(double zenithDeg, double altitudeKm, HottelClimate climate = HottelClimate.Tropical)
    {
        if (zenithDeg >= 90) return 0;
        double a = Math.Clamp(altitudeKm, 0, 2.5);
        var (r0, r1, rk) = climate switch
        {
            HottelClimate.Tropical => (0.95, 0.98, 1.02),
            HottelClimate.MidlatitudeSummer => (0.97, 0.99, 1.02),
            HottelClimate.SubarcticSummer => (0.99, 0.99, 1.01),
            HottelClimate.MidlatitudeWinter => (1.03, 1.01, 1.00),
            _ => throw new ArgumentOutOfRangeException(nameof(climate)),
        };
        double a0 = r0 * (0.4237 - 0.00821 * (6 - a) * (6 - a));
        double a1 = r1 * (0.5055 + 0.00595 * (6.5 - a) * (6.5 - a));
        double k = rk * (0.2711 + 0.01858 * (2.5 - a) * (2.5 - a));
        double cosZ = Math.Max(Math.Cos(zenithDeg * Deg), 1e-3);
        return a0 + a1 * Math.Exp(-k / cosZ);
    }

    /// <summary>
    /// Hottel beam model with the Liu &amp; Jordan diffuse transmittance τ_d = 0.271 − 0.294 τ_b
    /// (Duffie &amp; Beckman eqs. 2.8.1 and 2.8.5).
    /// </summary>
    /// <returns>DNI, DHI and GHI in W/m².</returns>
    public static Irradiance Hottel(SolarPosition sun, int dayOfYear, double altitudeKm = 0, HottelClimate climate = HottelClimate.Tropical)
    {
        if (!sun.IsAboveHorizon) return Irradiance.Zero;
        double g0n = SolarRadiation.ExtraterrestrialNormal(dayOfYear);
        double tb = HottelBeamTransmittance(sun.Zenith, altitudeKm, climate);
        double td = 0.271 - 0.294 * tb;
        double cosZ = Math.Cos(sun.Zenith * Deg);
        double dni = g0n * tb;
        double dhi = g0n * cosZ * td;
        return new Irradiance(dni, dhi, dni * cosZ + dhi);
    }
}
