using CivilEngineering.Core.Mathematics;
using CivilEngineering.Environment.Solar;

namespace CivilEngineering.Environment.Radiation;

/// <summary>Orientation of a plane surface.</summary>
/// <param name="Tilt">Slope from horizontal in degrees (0 = horizontal facing up, 90 = vertical).</param>
/// <param name="Azimuth">Azimuth of the outward normal's horizontal projection in degrees clockwise from north (0 = N, 90 = E, 180 = S, 270 = W).</param>
public readonly record struct SurfaceOrientation(double Tilt, double Azimuth)
{
    /// <summary>Horizontal surface facing up.</summary>
    public static SurfaceOrientation Horizontal => new(0, 0);

    /// <summary>Vertical surface facing the given azimuth in degrees.</summary>
    public static SurfaceOrientation Vertical(double azimuthDeg) => new(90, azimuthDeg);

    /// <summary>Outward unit normal (X = east, Y = north, Z = up).</summary>
    public Vec3 Normal => SolarCalculator.DirectionFromAngles(90.0 - Tilt, Azimuth);
}

/// <summary>Plane-of-array (POA) irradiance components in W/m².</summary>
/// <param name="Beam">Direct beam on the surface.</param>
/// <param name="SkyDiffuse">Sky diffuse on the surface.</param>
/// <param name="GroundReflected">Ground-reflected on the surface.</param>
/// <param name="AngleOfIncidence">Angle between the sun direction and the surface normal in degrees.</param>
public readonly record struct PlaneOfArrayIrradiance(double Beam, double SkyDiffuse, double GroundReflected, double AngleOfIncidence)
{
    /// <summary>Total irradiance on the surface in W/m².</summary>
    public double Total => Beam + SkyDiffuse + GroundReflected;
}

/// <summary>Sky diffuse transposition model.</summary>
public enum SkyDiffuseModel
{
    /// <summary>Liu &amp; Jordan isotropic sky (Duffie &amp; Beckman eq. 2.15.1).</summary>
    Isotropic,
    /// <summary>Hay &amp; Davies anisotropic sky with circumsolar component (Duffie &amp; Beckman eq. 2.16.4).</summary>
    HayDavies,
}

/// <summary>Irradiance on tilted surfaces (Duffie &amp; Beckman ch. 2.15–2.16).</summary>
public static class TiltedSurface
{
    private const double Deg = Math.PI / 180.0;

    /// <summary>Cosine of the angle of incidence of beam radiation on a surface (Duffie &amp; Beckman eq. 1.6.3 in sun/surface angles).</summary>
    public static double IncidenceCosine(SolarPosition sun, SurfaceOrientation surface)
    {
        double z = sun.Zenith * Deg, b = surface.Tilt * Deg;
        return Math.Cos(z) * Math.Cos(b) + Math.Sin(z) * Math.Sin(b) * Math.Cos((sun.Azimuth - surface.Azimuth) * Deg);
    }

    /// <summary>Isotropic-sky POA irradiance from DNI, DHI, GHI (W/m²) and ground albedo (0…1).</summary>
    public static PlaneOfArrayIrradiance Isotropic(SolarPosition sun, Irradiance irr, SurfaceOrientation surface, double albedo = 0.2) =>
        Compute(sun, irr, surface, albedo, SkyDiffuseModel.Isotropic, 0);

    /// <summary>
    /// Hay–Davies POA irradiance: anisotropy index A_i = DNI / G_on weights a circumsolar part
    /// projected like beam, the rest is isotropic.
    /// </summary>
    public static PlaneOfArrayIrradiance HayDavies(SolarPosition sun, Irradiance irr, SurfaceOrientation surface, int dayOfYear, double albedo = 0.2) =>
        Compute(sun, irr, surface, albedo, SkyDiffuseModel.HayDavies, SolarRadiation.ExtraterrestrialNormal(dayOfYear));

    /// <summary>POA irradiance with the chosen sky model (W/m²).</summary>
    public static PlaneOfArrayIrradiance Compute(SolarPosition sun, Irradiance irr, SurfaceOrientation surface, double albedo, SkyDiffuseModel model, double extraterrestrialNormal)
    {
        if (albedo < 0 || albedo > 1) throw new ArgumentOutOfRangeException(nameof(albedo), "Albedo must be within 0…1.");
        double cosT = IncidenceCosine(sun, surface);
        double aoi = Math.Acos(Math.Clamp(cosT, -1, 1)) / Deg;
        double dni = Clean(irr.DirectNormal), dhi = Clean(irr.DiffuseHorizontal), ghi = Clean(irr.GlobalHorizontal);
        double b = surface.Tilt * Deg;
        double viewSky = (1 + Math.Cos(b)) / 2, viewGround = (1 - Math.Cos(b)) / 2;
        double ground = ghi * albedo * viewGround;
        if (!sun.IsAboveHorizon) return new PlaneOfArrayIrradiance(0, dhi * viewSky, ground, aoi);

        double beam = dni * Math.Max(cosT, 0);
        double sky;
        if (model == SkyDiffuseModel.HayDavies)
        {
            if (!(extraterrestrialNormal > 0)) throw new ArgumentOutOfRangeException(nameof(extraterrestrialNormal));
            double ai = Math.Clamp(dni / extraterrestrialNormal, 0, 1);
            double cosZ = Math.Max(Math.Cos(sun.Zenith * Deg), Math.Cos(85 * Deg));
            double rb = Math.Max(cosT, 0) / cosZ;
            sky = dhi * ((1 - ai) * viewSky + ai * rb);
        }
        else
        {
            sky = dhi * viewSky;
        }
        return new PlaneOfArrayIrradiance(beam, sky, ground, aoi);
    }

    private static double Clean(double v) => double.IsNaN(v) || v < 0 ? 0 : v;
}
