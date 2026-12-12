using FluentAssertions;
using Log4YM.Server.Services;
using Xunit;

namespace Log4YM.Server.Tests.Tests.Services;

[Trait("Category", "Unit")]
public class MaidenheadTests
{
    [Fact]
    public void ToLatLon_FourCharacters_IsCentreOfSquare()
    {
        // FN42: 42-43 N, 72-70 W
        var c = Maidenhead.ToLatLon("FN42")!.Value;
        c.Latitude.Should().BeApproximately(42.5, 1e-9);
        c.Longitude.Should().BeApproximately(-71.0, 1e-9);
    }

    [Fact]
    public void ToLatLon_SixCharacters_IsCentreOfSubsquare()
    {
        // FN42hn: west -72 + 7*(2/24), south 42 + 13*(1/24)
        var c = Maidenhead.ToLatLon("fn42hn")!.Value;
        c.Latitude.Should().BeApproximately(42 + 13.5 / 24, 1e-9);
        c.Longitude.Should().BeApproximately(-72 + 7.5 * 2 / 24, 1e-9);
    }

    [Fact]
    public void ToLatLon_EightCharacters_UsesSubsquare()
    {
        Maidenhead.ToLatLon("FN42HN12").Should().Be(Maidenhead.ToLatLon("FN42HN"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("FN4")]
    [InlineData("SN42")]   // field letters only go to R
    [InlineData("FNA2")]
    [InlineData("FN42YZ")] // subsquare letters only go to X
    public void ToLatLon_Invalid_IsNull(string? grid)
    {
        Maidenhead.ToLatLon(grid).Should().BeNull();
    }

    [Fact]
    public void ToLatLon_RR73_IsAValidLocator()
    {
        // RR73 is a real square in the Arctic as well as the FT8 sign-off, so callers that read
        // grids out of FT8 messages must skip RR73 themselves.
        Maidenhead.ToLatLon("RR73").Should().NotBeNull();
    }

    [Theory]
    [InlineData(42.36, -71.06, true)]  // Boston
    [InlineData(43.5, -71.0, false)]
    [InlineData(42.5, -69.9, false)]
    public void Contains_ChecksTheSquare(double lat, double lon, bool expected)
    {
        Maidenhead.Contains("FN42", lat, lon).Should().Be(expected);
    }

    [Fact]
    public void ToLatLon_SouthWestCorner_PM95()
    {
        // PM95 (Tokyo): 35-36 N, 138-140 E
        var c = Maidenhead.ToLatLon("PM95")!.Value;
        c.Latitude.Should().BeApproximately(35.5, 1e-9);
        c.Longitude.Should().BeApproximately(139.0, 1e-9);
    }
}

[Trait("Category", "Unit")]
public class CallsignLocatorTests
{
    [Fact]
    public void QrzInsideOnAirGrid_KeepsPreciseQrzCoordinates()
    {
        CallsignLocator.Resolve(42.36, -71.06, "FN42li", "FN42")
            .Should().Be(("FN42", 42.36, -71.06));
    }

    [Fact]
    public void QrzOutsideOnAirGrid_UsesOnAirGrid()
    {
        // Home QRZ address in Boston, operating portable from Maine (FN54)
        var (grid, lat, lon) = CallsignLocator.Resolve(42.36, -71.06, "FN42li", "FN54");
        grid.Should().Be("FN54");
        lat.Should().BeApproximately(44.5, 1e-9);
        lon.Should().BeApproximately(-69.0, 1e-9);
    }

    [Fact]
    public void NoQrz_UsesOnAirGrid()
    {
        var (grid, lat, lon) = CallsignLocator.Resolve(null, null, null, "pm95");
        grid.Should().Be("PM95");
        lat.Should().BeApproximately(35.5, 1e-9);
        lon.Should().BeApproximately(139.0, 1e-9);
    }

    [Fact]
    public void QrzOnly_UsesQrz()
    {
        CallsignLocator.Resolve(42.36, -71.06, "FN42li", null)
            .Should().Be(("FN42li", 42.36, -71.06));
    }

    [Fact]
    public void QrzGridWithoutCoordinates_UsesItsCentre()
    {
        var (grid, lat, lon) = CallsignLocator.Resolve(null, null, "FN42", null);
        grid.Should().Be("FN42");
        lat.Should().BeApproximately(42.5, 1e-9);
        lon.Should().BeApproximately(-71.0, 1e-9);
    }

    [Fact]
    public void InvalidOnAirGrid_IsIgnored()
    {
        CallsignLocator.Resolve(42.36, -71.06, "FN42li", "-12")
            .Should().Be(("FN42li", 42.36, -71.06));
    }

    [Fact]
    public void Nothing_GivesNoLocation()
    {
        CallsignLocator.Resolve(null, null, null, null).Should().Be(((string?)null, (double?)null, (double?)null));
    }
}
