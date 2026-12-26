namespace RadioLibrary.Satellites;

/// <summary>A place on the earth.</summary>
/// <param name="Latitude">In degrees, north is positive.</param>
/// <param name="Longitude">In degrees, east is positive.</param>
/// <param name="Altitude">In m.</param>
public readonly record struct Place(double Latitude, double Longitude, double Altitude = 0)
{
    /// <summary>In km, of the earth in WGS 84.</summary>
    internal const double Radius = 6378.137, Flattening = 1 / 298.257223563, Squared = Flattening * (2 - Flattening);

    /// <summary>The square that radio amateurs tell each other, such as "JO22" or "JO22kf".</summary>
    /// <returns>The middle of the square.</returns>
    /// <exception cref="FormatException">It is none.</exception>
    public static Place FromLocator(string locator)
    {
        ArgumentNullException.ThrowIfNull(locator);
        string text = locator.Trim().ToUpperInvariant();
        double longitude = -180, latitude = -90, width = 360, height = 180;
        bool right = text.Length is 2 or 4 or 6 or 8;
        for (int n = 0; right && n < text.Length; n += 2)
        {
            // 18 letters, 10 digits, 24 letters, 10 digits
            int count = n switch { 0 => 18, 4 => 24, _ => 10 };
            int a = text[n] - (count == 10 ? '0' : 'A'), b = text[n + 1] - (count == 10 ? '0' : 'A');
            right = a >= 0 && a < count && b >= 0 && b < count;
            (width, height) = (width / count, height / count);
            (longitude, latitude) = (longitude + a * width, latitude + b * height);
        }
        return right ? new(latitude + height / 2, longitude + width / 2) : throw new FormatException($"\"{locator}\" is no locator.");
    }

    /// <summary>The locator, with six characters.</summary>
    public string Locator
    {
        get
        {
            double a = Math.Clamp((Longitude + 540) % 360, 0, 359.99999) / 20, b = Math.Clamp(Latitude + 90, 0, 179.99999) / 10;
            var text = new char[6];
            for (int n = 0; n < 3; n++)
            {
                char first = n switch { 0 => 'A', 1 => '0', _ => 'a' };
                (text[2 * n], text[2 * n + 1]) = ((char)(first + (int)a), (char)(first + (int)b));
                int next = n == 0 ? 10 : 24;
                (a, b) = (a % 1 * next, b % 1 * next);
            }
            return new(text);
        }
    }

    internal bool IsValid => Math.Abs(Latitude) <= 90 && Math.Abs(Longitude) <= 360 && double.IsFinite(Altitude);
}
