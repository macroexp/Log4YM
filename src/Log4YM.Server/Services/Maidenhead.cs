namespace Log4YM.Server.Services;

/// <summary>
/// Maidenhead locator ("grid square") helpers. Mirrors the web app's utils/maidenhead.ts.
/// </summary>
public static class Maidenhead
{
    /// <summary>
    /// Bounds of a 4- or 6-character locator (e.g. FN42, FN42hn), or null if it isn't one.
    /// 8-character locators are accepted and treated as their 6-character subsquare.
    /// </summary>
    public static (double South, double West, double North, double East)? Bounds(string? grid)
    {
        if (string.IsNullOrWhiteSpace(grid)) return null;
        var g = grid.Trim().ToUpperInvariant();
        if (g.Length == 8) g = g[..6];
        if (g.Length != 4 && g.Length != 6) return null;

        if (g[0] is < 'A' or > 'R' || g[1] is < 'A' or > 'R') return null;
        if (!char.IsAsciiDigit(g[2]) || !char.IsAsciiDigit(g[3])) return null;

        var west = -180.0 + (g[0] - 'A') * 20 + (g[2] - '0') * 2;
        var south = -90.0 + (g[1] - 'A') * 10 + (g[3] - '0');
        double width = 2, height = 1;

        if (g.Length == 6)
        {
            if (g[4] is < 'A' or > 'X' || g[5] is < 'A' or > 'X') return null;
            width = 2.0 / 24;
            height = 1.0 / 24;
            west += (g[4] - 'A') * width;
            south += (g[5] - 'A') * height;
        }

        return (south, west, south + height, west + width);
    }

    /// <summary>Centre of the locator, or null if it isn't one.</summary>
    public static (double Latitude, double Longitude)? ToLatLon(string? grid)
    {
        var b = Bounds(grid);
        if (b is null) return null;
        var (s, w, n, e) = b.Value;
        return ((s + n) / 2, (w + e) / 2);
    }

    /// <summary>True when the point lies inside the locator's square.</summary>
    public static bool Contains(string? grid, double latitude, double longitude)
    {
        var b = Bounds(grid);
        if (b is null) return false;
        var (s, w, n, e) = b.Value;
        return latitude >= s && latitude <= n && longitude >= w && longitude <= e;
    }
}

/// <summary>
/// Where to put a station on the map, from its QRZ record and/or the grid it reports on the air
/// (e.g. from WSJT-X).
/// </summary>
public static class CallsignLocator
{
    /// <summary>
    /// QRZ coordinates are the most precise, so they win when they fall inside the on-air grid or
    /// when there is no on-air grid. If they are outside it (portable, outdated QRZ address) or
    /// missing, the on-air grid's centre is used, then the QRZ grid's centre.
    /// </summary>
    public static (string? Grid, double? Latitude, double? Longitude) Resolve(
        double? qrzLatitude, double? qrzLongitude, string? qrzGrid, string? onAirGrid)
    {
        var onAir = Maidenhead.Bounds(onAirGrid) is null ? null : onAirGrid!.Trim().ToUpperInvariant();
        var hasQrz = qrzLatitude.HasValue && qrzLongitude.HasValue;

        if (hasQrz && (onAir is null || Maidenhead.Contains(onAir, qrzLatitude!.Value, qrzLongitude!.Value)))
        {
            return (onAir ?? qrzGrid, qrzLatitude, qrzLongitude);
        }

        if (onAir is not null)
        {
            var c = Maidenhead.ToLatLon(onAir)!.Value;
            return (onAir, c.Latitude, c.Longitude);
        }

        var fromQrzGrid = Maidenhead.ToLatLon(qrzGrid);
        return fromQrzGrid is null
            ? (qrzGrid, null, null)
            : (qrzGrid, fromQrzGrid.Value.Latitude, fromQrzGrid.Value.Longitude);
    }
}
