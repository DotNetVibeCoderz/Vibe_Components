using CivilEngineering.Environment.Radiation;
using CivilEngineering.Environment.Solar;
using CivilEngineering.Environment.Weather;

namespace CivilEngineering.Environment.Thermal;

/// <summary>Thermal mass classes of ISO 13790:2008 Table 12.</summary>
public enum ThermalMassClass
{
    /// <summary>A_m = 2.5 A_f, C_m = 80 kJ/K per m² floor.</summary>
    VeryLight,
    /// <summary>A_m = 2.5 A_f, C_m = 110 kJ/K per m² floor.</summary>
    Light,
    /// <summary>A_m = 2.5 A_f, C_m = 165 kJ/K per m² floor.</summary>
    Medium,
    /// <summary>A_m = 3.0 A_f, C_m = 260 kJ/K per m² floor.</summary>
    Heavy,
    /// <summary>A_m = 3.5 A_f, C_m = 370 kJ/K per m² floor.</summary>
    VeryHeavy,
}

/// <summary>Opaque external surface of a zone.</summary>
/// <param name="Name">Display name.</param>
/// <param name="Area">Area in m².</param>
/// <param name="UValue">U-value in W/(m²·K).</param>
/// <param name="Orientation">Tilt/azimuth (roof: tilt 0).</param>
/// <param name="SolarAbsorptance">Outer-surface solar absorptance (0…1).</param>
public sealed record ZoneSurface(string Name, double Area, double UValue, SurfaceOrientation Orientation, double SolarAbsorptance = 0.6);

/// <summary>Window of a zone.</summary>
/// <param name="Name">Display name.</param>
/// <param name="Area">Overall window area (glass + frame) in m².</param>
/// <param name="UValue">Window U-value in W/(m²·K).</param>
/// <param name="Shgc">Solar heat gain coefficient (g-value) of the glazing at normal incidence.</param>
/// <param name="Orientation">Tilt/azimuth.</param>
/// <param name="GlazedFraction">Glazed fraction of the window area (1 − frame fraction).</param>
/// <param name="ShadingFactor">External shading reduction factor F_sh (0…1, 1 = unshaded).</param>
public sealed record ZoneWindow(string Name, double Area, double UValue, double Shgc, SurfaceOrientation Orientation, double GlazedFraction = 0.8, double ShadingFactor = 1.0);

/// <summary>Single thermal zone for the hourly simulation.</summary>
/// <param name="FloorArea">Conditioned floor area A_f in m².</param>
/// <param name="Height">Average storey height in m (zone volume = A_f × height).</param>
/// <param name="Opaque">External opaque surfaces.</param>
/// <param name="Windows">Windows.</param>
/// <param name="AirChangesPerHour">Ventilation + infiltration in air changes per hour (&gt; 0).</param>
/// <param name="InternalGainsDensity">Peak internal gains (people, lighting, equipment) in W/m² floor.</param>
/// <param name="GainProfile">24 hourly multipliers (0…1) applied to the internal gains; null = office profile 08–18 h.</param>
/// <param name="Mass">Thermal mass class.</param>
/// <param name="HeatingSetpoint">Heating set-point in °C; null = no heating.</param>
/// <param name="CoolingSetpoint">Cooling set-point in °C; null = free-running (no cooling).</param>
/// <param name="CoolingCapacity">Maximum cooling power in W.</param>
/// <param name="HeatingCapacity">Maximum heating power in W.</param>
/// <param name="IncludeSkyRadiation">Include the ISO 13790 eq. 44 long-wave radiation loss of opaque surfaces to the sky (Δθ_er = 11 K).</param>
public sealed record ThermalZone(
    double FloorArea,
    double Height,
    IReadOnlyList<ZoneSurface> Opaque,
    IReadOnlyList<ZoneWindow> Windows,
    double AirChangesPerHour = 0.5,
    double InternalGainsDensity = 20,
    double[]? GainProfile = null,
    ThermalMassClass Mass = ThermalMassClass.Medium,
    double? HeatingSetpoint = null,
    double? CoolingSetpoint = 26,
    double CoolingCapacity = double.PositiveInfinity,
    double HeatingCapacity = double.PositiveInfinity,
    bool IncludeSkyRadiation = true)
{
    /// <summary>Office occupancy profile: full gains 08:00–18:00, 15 % otherwise.</summary>
    public static double[] OfficeProfile =>
        [0.15, 0.15, 0.15, 0.15, 0.15, 0.15, 0.15, 0.15, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0.15, 0.15, 0.15, 0.15, 0.15, 0.15];

    /// <summary>
    /// A rectangular single-storey box zone: four walls of <paramref name="wall"/> with a
    /// window-to-wall ratio <paramref name="wwr"/> on each façade and a roof of <paramref name="roof"/>.
    /// </summary>
    public static ThermalZone Box(double width, double depth, double height, Construction wall, Construction roof, double wwr, double windowU = 5.8, double shgc = 0.6, double ach = 0.5)
    {
        ArgumentNullException.ThrowIfNull(wall);
        ArgumentNullException.ThrowIfNull(roof);
        if (!(width > 0 && depth > 0 && height > 0)) throw new ArgumentOutOfRangeException(nameof(width), "Dimensions must be positive.");
        if (wwr is < 0 or >= 1) throw new ArgumentOutOfRangeException(nameof(wwr));
        var opaque = new List<ZoneSurface>();
        var windows = new List<ZoneWindow>();
        (string n, double az, double len)[] faces = [("North", 0, width), ("East", 90, depth), ("South", 180, width), ("West", 270, depth)];
        foreach (var (n, az, len) in faces)
        {
            double gross = len * height;
            opaque.Add(new ZoneSurface($"{n} wall", gross * (1 - wwr), wall.UValue, SurfaceOrientation.Vertical(az)));
            if (wwr > 0) windows.Add(new ZoneWindow($"{n} window", gross * wwr, windowU, shgc, SurfaceOrientation.Vertical(az)));
        }
        opaque.Add(new ZoneSurface("Roof", width * depth, roof.UValue, SurfaceOrientation.Horizontal, 0.7));
        return new ThermalZone(width * depth, height, opaque, windows, ach);
    }
}

/// <summary>Hourly simulation results (arrays aligned with the weather records).</summary>
/// <param name="Times">Local standard time at the end of each hour.</param>
/// <param name="OutdoorTemperature">Outdoor dry-bulb in °C.</param>
/// <param name="AirTemperature">Zone air temperature in °C.</param>
/// <param name="OperativeTemperature">Operative temperature (0.3 θ_air + 0.7 θ_s) in °C.</param>
/// <param name="MassTemperature">Thermal-mass node temperature in °C.</param>
/// <param name="CoolingLoad">Sensible cooling delivered in W (positive).</param>
/// <param name="HeatingLoad">Heating delivered in W (positive).</param>
/// <param name="SolarGains">Solar gains through windows and opaque surfaces in W.</param>
/// <param name="InternalGains">Internal gains in W.</param>
public sealed record ThermalSimulationResult(
    DateTime[] Times,
    double[] OutdoorTemperature,
    double[] AirTemperature,
    double[] OperativeTemperature,
    double[] MassTemperature,
    double[] CoolingLoad,
    double[] HeatingLoad,
    double[] SolarGains,
    double[] InternalGains)
{
    /// <summary>Total sensible cooling energy in kWh.</summary>
    public double CoolingEnergyKWh { get { double s = 0; foreach (var v in CoolingLoad) s += v; return s / 1000; } }

    /// <summary>Total heating energy in kWh.</summary>
    public double HeatingEnergyKWh { get { double s = 0; foreach (var v in HeatingLoad) s += v; return s / 1000; } }

    /// <summary>Peak cooling load in W.</summary>
    public double PeakCooling { get { double m = 0; foreach (var v in CoolingLoad) if (v > m) m = v; return m; } }

    /// <summary>Hours with operative temperature above <paramref name="threshold"/> °C (overheating / discomfort hours).</summary>
    public int HoursAbove(double threshold)
    {
        int n = 0;
        foreach (var v in OperativeTemperature) if (v > threshold) n++;
        return n;
    }

    /// <summary>Monthly cooling energy in kWh (index 0 = January).</summary>
    public double[] MonthlyCoolingKWh()
    {
        var m = new double[12];
        for (int i = 0; i < Times.Length; i++) m[Times[i].AddMinutes(-30).Month - 1] += CoolingLoad[i] / 1000;
        return m;
    }
}

/// <summary>
/// Hourly single-zone RC-network simulation using the ISO 13790:2008 simple hourly method
/// (5R1C network, Annex C): air, surface and mass nodes coupled by H_ve, H_tr,is, H_tr,w, H_tr,ms,
/// H_tr,em with one capacitance C_m, integrated by Crank–Nicolson, with ideal heating/cooling to
/// set-points (§C.4). Solar gains on windows and opaque surfaces (sol-air, eq. 44 incl. the sky
/// radiation term) use Hay–Davies plane-of-array irradiance from the weather data.
/// </summary>
public static class ZoneSimulation
{
    private const double RhoCpAir = 1200.0;  // J/(m³K)
    private const double Rse = 0.04;          // m²K/W
    private const double SkyDeltaT = 11.0;    // K, ISO 13790 §11.4.6
    private const double HrRadiative = 4.5;   // W/(m²K) = 5ε with ε = 0.9

    /// <summary>Runs the simulation over every record of <paramref name="weather"/> (with a 7-day warm-up on the first day).</summary>
    public static ThermalSimulationResult Run(ThermalZone zone, WeatherData weather)
    {
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentNullException.ThrowIfNull(weather);
        if (!(zone.FloorArea > 0) || !(zone.Height > 0)) throw new ArgumentOutOfRangeException(nameof(zone), "Floor area and height must be positive.");
        if (!(zone.AirChangesPerHour > 0)) throw new ArgumentOutOfRangeException(nameof(zone), "Air change rate must be positive.");
        var profile = zone.GainProfile ?? ThermalZone.OfficeProfile;
        if (profile.Length != 24) throw new ArgumentException("Gain profile must have 24 hourly values.", nameof(zone));

        double af = zone.FloorArea;
        var (amFactor, cmPerM2) = zone.Mass switch
        {
            ThermalMassClass.VeryLight => (2.5, 80_000.0),
            ThermalMassClass.Light => (2.5, 110_000.0),
            ThermalMassClass.Medium => (2.5, 165_000.0),
            ThermalMassClass.Heavy => (3.0, 260_000.0),
            ThermalMassClass.VeryHeavy => (3.5, 370_000.0),
            _ => throw new ArgumentOutOfRangeException(nameof(zone)),
        };
        double am = amFactor * af, cm = cmPerM2 * af, atot = 4.5 * af;
        double hve = RhoCpAir * zone.AirChangesPerHour * af * zone.Height / 3600.0;
        double htrW = 0, htrOp = 0;
        foreach (var w in zone.Windows ?? []) htrW += w.UValue * w.Area;
        foreach (var s in zone.Opaque ?? []) htrOp += s.UValue * s.Area;
        double htrIs = 3.45 * atot, htrMs = 9.1 * am;
        double htrEm;
        if (htrOp <= 0) htrEm = 0;
        else
        {
            double inv = 1 / htrOp - 1 / htrMs;
            if (inv <= 0) throw new ArgumentException("Opaque conductance exceeds the mass coupling conductance; check U-values and areas.", nameof(zone));
            htrEm = 1 / inv;
        }
        double h1 = 1 / (1 / hve + 1 / htrIs);
        double h2 = h1 + htrW;
        double h3 = 1 / (1 / h2 + 1 / htrMs);
        double cmh = cm / 3600.0;

        int n = weather.Count;
        var times = new DateTime[n];
        var tOut = new double[n];
        var tAir = new double[n];
        var tOp = new double[n];
        var tMass = new double[n];
        var qc = new double[n];
        var qh = new double[n];
        var qSol = new double[n];
        var qInt = new double[n];

        // Pre-compute solar gains.
        var loc = weather.Location;
        for (int i = 0; i < n; i++)
        {
            var r = weather.Records[i];
            var mid = r.MidpointTime;
            var sun = SolarCalculator.Position(loc, mid);
            int doy = mid.DayOfYear;
            var irr = Insolation.ToIrradiance(r, sun, doy);
            double g0n = SolarRadiation.ExtraterrestrialNormal(doy);
            double sol = 0;
            foreach (var w in zone.Windows ?? [])
            {
                double poa = TiltedSurface.Compute(sun, irr, w.Orientation, 0.2, SkyDiffuseModel.HayDavies, g0n).Total;
                sol += w.Shgc * w.GlazedFraction * w.ShadingFactor * w.Area * poa;
            }
            foreach (var s in zone.Opaque ?? [])
            {
                double poa = TiltedSurface.Compute(sun, irr, s.Orientation, 0.2, SkyDiffuseModel.HayDavies, g0n).Total;
                double fr = zone.IncludeSkyRadiation ? (1 + Math.Cos(s.Orientation.Tilt * Math.PI / 180)) / 2 : 0; // view factor to sky
                sol += s.SolarAbsorptance * Rse * s.UValue * s.Area * poa - fr * Rse * s.UValue * s.Area * HrRadiative * SkyDeltaT;
            }
            qSol[i] = sol;
            qInt[i] = zone.InternalGainsDensity * af * profile[mid.Hour];
            times[i] = r.Time;
            tOut[i] = double.IsNaN(r.DryBulb) ? (i > 0 ? tOut[i - 1] : 25) : r.DryBulb;
        }

        double thetaM = tOut[0];
        // Warm-up: repeat the first day seven times.
        int warm = Math.Min(24, n);
        for (int rep = 0; rep < 7; rep++)
            for (int i = 0; i < warm; i++)
                thetaM = Step(i, thetaM, out _, out _, out _, out _);

        for (int i = 0; i < n; i++)
        {
            thetaM = Step(i, thetaM, out double air, out double op, out double phi, out double mAvg);
            tAir[i] = air;
            tOp[i] = op;
            tMass[i] = mAvg;
            if (phi < 0) qc[i] = -phi; else qh[i] = phi;
        }

        return new ThermalSimulationResult(times, tOut, tAir, tOp, tMass, qc, qh, qSol, qInt);

        double Step(int i, double thetaMPrev, out double air, out double op, out double phiHc, out double massAvg)
        {
            double te = tOut[i];
            double phiInt = qInt[i], phiSol = qSol[i];
            double phiIa = 0.5 * phiInt;
            double phiM = am / atot * (0.5 * phiInt + phiSol);
            double phiSt = (1 - am / atot - htrW / (9.1 * atot)) * (0.5 * phiInt + phiSol);

            var free = Solve(0);
            phiHc = 0;
            var final = free;
            if (zone.HeatingSetpoint is { } hs && free.Air < hs)
            {
                var ten = Solve(10 * af);
                double need = 10 * af * (hs - free.Air) / (ten.Air - free.Air);
                phiHc = Math.Min(need, zone.HeatingCapacity);
                final = Solve(phiHc);
            }
            else if (zone.CoolingSetpoint is { } cs && free.Air > cs)
            {
                var ten = Solve(-10 * af);
                double need = -10 * af * (cs - free.Air) / (ten.Air - free.Air);
                phiHc = Math.Max(need, -zone.CoolingCapacity);
                final = Solve(phiHc);
            }
            air = final.Air;
            op = 0.3 * final.Air + 0.7 * final.Surface;
            massAvg = final.MassAvg;
            return final.MassEnd;

            (double Air, double Surface, double MassEnd, double MassAvg) Solve(double phi)
            {
                double ia = phiIa + phi;
                double mtot = phiM + htrEm * te + h3 * (phiSt + htrW * te + h1 * (ia / hve + te)) / h2;
                double mEnd = (thetaMPrev * (cmh - 0.5 * (h3 + htrEm)) + mtot) / (cmh + 0.5 * (h3 + htrEm));
                double mAvgL = 0.5 * (mEnd + thetaMPrev);
                double ts = (htrMs * mAvgL + phiSt + htrW * te + h1 * (te + ia / hve)) / (htrMs + htrW + h1);
                double ta = (htrIs * ts + hve * te + ia) / (htrIs + hve);
                return (ta, ts, mEnd, mAvgL);
            }
        }
    }
}
