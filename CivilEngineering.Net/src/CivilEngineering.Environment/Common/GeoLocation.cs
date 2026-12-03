namespace CivilEngineering.Environment;

/// <summary>
/// Geographic site used by solar, weather and energy calculations.
/// </summary>
/// <param name="Latitude">Latitude in decimal degrees, north positive (−90…90).</param>
/// <param name="Longitude">Longitude in decimal degrees, east positive (−180…180).</param>
/// <param name="UtcOffsetHours">Standard time zone offset from UTC in hours (e.g. +7 for WIB, Jakarta).</param>
/// <param name="Elevation">Site elevation above mean sea level in metres.</param>
/// <param name="Name">Display name.</param>
public readonly record struct GeoLocation(double Latitude, double Longitude, double UtcOffsetHours, double Elevation = 0, string Name = "")
{
    /// <summary>Jakarta, Indonesia (WIB, UTC+7).</summary>
    public static GeoLocation Jakarta => new(-6.2, 106.8167, 7, 8, "Jakarta");

    /// <summary>Bandung, Indonesia (WIB, UTC+7).</summary>
    public static GeoLocation Bandung => new(-6.9147, 107.6098, 7, 768, "Bandung");

    /// <summary>Surabaya, Indonesia (WIB, UTC+7).</summary>
    public static GeoLocation Surabaya => new(-7.2575, 112.7521, 7, 5, "Surabaya");

    /// <summary>Denpasar, Bali, Indonesia (WITA, UTC+8).</summary>
    public static GeoLocation Denpasar => new(-8.65, 115.2167, 8, 4, "Denpasar");

    /// <summary>Singapore (UTC+8).</summary>
    public static GeoLocation Singapore => new(1.3521, 103.8198, 8, 15, "Singapore");

    /// <summary>London, United Kingdom (GMT, UTC+0).</summary>
    public static GeoLocation London => new(51.5074, -0.1278, 0, 11, "London");

    /// <summary>Validates the coordinate ranges and returns the instance.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Latitude, longitude or offset out of range.</exception>
    public GeoLocation Validate()
    {
        if (double.IsNaN(Latitude) || Latitude < -90 || Latitude > 90)
            throw new ArgumentOutOfRangeException(nameof(Latitude), Latitude, "Latitude must be within −90…90 degrees.");
        if (double.IsNaN(Longitude) || Longitude < -180 || Longitude > 180)
            throw new ArgumentOutOfRangeException(nameof(Longitude), Longitude, "Longitude must be within −180…180 degrees.");
        if (double.IsNaN(UtcOffsetHours) || UtcOffsetHours < -14 || UtcOffsetHours > 14)
            throw new ArgumentOutOfRangeException(nameof(UtcOffsetHours), UtcOffsetHours, "UTC offset must be within −14…14 hours.");
        return this;
    }
}
