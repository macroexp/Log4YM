using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Log4YM.Contracts.Models;
using Log4YM.Server.Services;
using Xunit;

namespace Log4YM.Server.Tests.Tests.Services;

[Trait("Category", "Unit")]
public class QsoCompletionServiceTests
{
    private readonly Mock<ICallsignLookupService> _lookup = new();
    private readonly QsoCompletionService _completion;

    public QsoCompletionServiceTests()
    {
        _lookup.Setup(l => l.LookupAsync(It.IsAny<string>())).ReturnsAsync((QrzCallsignInfo?)null);
        _completion = new QsoCompletionService(_lookup.Object, NullLogger<QsoCompletionService>.Instance)
        {
            QrzTimeout = TimeSpan.FromMilliseconds(300),
        };
    }

    private static QrzCallsignInfo Qrz(string? first = "Robert", string? last = "Smith", string? grid = "FN42li",
        double? lat = 42.36, double? lon = -71.06) => new(
        Callsign: "K1ABC", Name: last, FirstName: first, Address: null, City: "Boston", State: "MA",
        Country: "United States", Grid: grid, Latitude: lat, Longitude: lon, Dxcc: 291, CqZone: 5, ItuZone: 8,
        Email: null, QslManager: null, ImageUrl: null, LicenseExpiration: null);

    private static Qso Qso(string call = "K1ABC", string? grid = null, string? name = null) => new()
    {
        Callsign = call,
        Band = "20m",
        Mode = "FT8",
        QsoDate = new DateTime(2026, 12, 12, 20, 15, 0, DateTimeKind.Utc),
        TimeOn = "201500",
        Grid = grid,
        Name = name,
        Station = new StationInfo { Grid = grid, Name = name },
    };

    #region QRZ details

    [Fact]
    public async Task Complete_FillsNameAndDetailsFromQrz()
    {
        _lookup.Setup(l => l.LookupAsync("K1ABC")).ReturnsAsync(Qrz());
        var qso = Qso(grid: "FN42");

        await _completion.CompleteAsync(qso);

        qso.Name.Should().Be("Robert Smith");
        qso.Station!.Name.Should().Be("Robert Smith");
        qso.Station.Qth.Should().Be("Boston");
        qso.Station.State.Should().Be("MA");
        qso.Station.CqZone.Should().Be(5);
        qso.Station.ItuZone.Should().Be(8);
        qso.Station.Dxcc.Should().Be(291);
        // QRZ coordinates fall inside the grid worked, so the precise ones are kept
        qso.Station.Latitude.Should().Be(42.36);
        qso.Station.Longitude.Should().Be(-71.06);
    }

    [Fact]
    public async Task Complete_KeepsWhatWasSupplied()
    {
        _lookup.Setup(l => l.LookupAsync("K1ABC")).ReturnsAsync(Qrz(grid: "FN31pr"));
        var qso = Qso(grid: "FN42", name: "Bob");

        await _completion.CompleteAsync(qso);

        qso.Name.Should().Be("Bob");
        qso.Station!.Name.Should().Be("Bob");
        qso.Grid.Should().Be("FN42");
        qso.Station.Grid.Should().Be("FN42");
    }

    [Fact]
    public async Task Complete_NameOnlyInStation_IsKept()
    {
        // A save from the Log Entry panel puts the typed name in Station.Name
        _lookup.Setup(l => l.LookupAsync("K1ABC")).ReturnsAsync(Qrz());
        var qso = Qso();
        qso.Station!.Name = "Bobby";

        await _completion.CompleteAsync(qso);

        qso.Station.Name.Should().Be("Bobby");
        qso.Name.Should().BeNull();
    }

    [Fact]
    public async Task Complete_QrzAddressOutsideGridWorked_UsesGridForLocation()
    {
        _lookup.Setup(l => l.LookupAsync("K1ABC")).ReturnsAsync(Qrz());
        var qso = Qso(grid: "FN54");

        await _completion.CompleteAsync(qso);

        qso.Station!.Latitude.Should().BeApproximately(44.5, 1e-9);
        qso.Station.Longitude.Should().BeApproximately(-69.0, 1e-9);
    }

    [Fact]
    public async Task Complete_NoGrid_UsesQrzGrid()
    {
        _lookup.Setup(l => l.LookupAsync("K1ABC")).ReturnsAsync(Qrz());
        var qso = Qso();

        await _completion.CompleteAsync(qso);

        qso.Grid.Should().Be("FN42li");
        qso.Station!.Grid.Should().Be("FN42li");
    }

    [Theory]
    [InlineData("Robert", "Smith", "Robert Smith")]
    [InlineData(null, "Smith", "Smith")]
    [InlineData("Robert", null, "Robert")]
    [InlineData(" ", " ", null)]
    public void ApplyQrz_BuildsFullName(string? first, string? last, string? expected)
    {
        var qso = Qso();

        QsoCompletionService.ApplyQrz(qso, Qrz(first, last));

        qso.Name.Should().Be(expected);
    }

    #endregion

    #region Country from cty.dat

    [Fact]
    public async Task Complete_MissingCountry_ComesFromCallsignPrefix()
    {
        var qso = Qso(call: "JA1XYZ");

        await _completion.CompleteAsync(qso);

        qso.Country.Should().Be("Japan");
        qso.Continent.Should().Be("AS");
        qso.Station!.Country.Should().Be("Japan");
    }

    [Fact]
    public async Task Complete_CountryAlreadySet_IsKept()
    {
        var qso = Qso(call: "JA1XYZ");
        qso.Country = "Ogasawara";
        qso.Continent = "AS";

        await _completion.CompleteAsync(qso);

        qso.Country.Should().Be("Ogasawara");
    }

    #endregion

    #region QRZ unavailable

    [Fact]
    public async Task Complete_NoQrzRecord_LeavesFieldsEmpty()
    {
        var qso = Qso();

        await _completion.CompleteAsync(qso);

        qso.Name.Should().BeNull();
        qso.Station!.Qth.Should().BeNull();
    }

    [Fact]
    public async Task Complete_QrzFails_DoesNotThrow()
    {
        _lookup.Setup(l => l.LookupAsync(It.IsAny<string>())).ThrowsAsync(new HttpRequestException("offline"));
        var qso = Qso(call: "JA1XYZ");

        var act = () => _completion.CompleteAsync(qso);

        await act.Should().NotThrowAsync();
        qso.Country.Should().Be("Japan"); // cty still applied
    }

    [Fact]
    public async Task Complete_QrzTooSlow_GoesAheadWithoutIt()
    {
        _lookup.Setup(l => l.LookupAsync(It.IsAny<string>()))
            .Returns(async () => { await Task.Delay(5000); return Qrz(); });
        var qso = Qso();
        var started = DateTime.UtcNow;

        await _completion.CompleteAsync(qso);

        (DateTime.UtcNow - started).Should().BeLessThan(TimeSpan.FromSeconds(3));
        qso.Name.Should().BeNull();
    }

    #endregion
}
