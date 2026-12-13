using FluentAssertions;
using Log4YM.Contracts.Models;
using Log4YM.Server.Core.Database.LiteDb;
using Log4YM.Server.Services;
using Log4YM.Server.Tests.Fixtures;
using Xunit;

namespace Log4YM.Server.Tests.Tests.Services;

[Trait("Category", "Unit")]
public class QsoFrequencyUnitsTests
{
    [Theory]
    [InlineData(14.074, "20m", 14_074.0)]
    [InlineData(14.0755, "20m", 14_075.5)]
    [InlineData(7.074, "40m", 7_074.0)]
    [InlineData(0.1375, "2190m", 137.5)]
    [InlineData(0.4742, "630m", 474.2)]
    [InlineData(144.174, "2m", 144_174.0)]
    [InlineData(432.065, "70cm", 432_065.0)]
    [InlineData(1296.2, "23cm", 1_296_200.0)]
    [InlineData(10368.1, "3cm", 10_368_100.0)]
    [InlineData(14.074, "20M", 14_074.0)] // band case doesn't matter
    public void LegacyMhzToKhz_ConvertsMhzValuesThatMatchTheBand(double stored, string band, double expectedKhz)
    {
        QsoFrequencyUnits.LegacyMhzToKhz(stored, band).Should().BeApproximately(expectedKhz, 0.0001);
    }

    [Theory]
    [InlineData(14_074.0, "20m")]
    [InlineData(137.5, "2190m")]     // LF in kHz is below 1000 but already right
    [InlineData(474.2, "630m")]
    [InlineData(144_174.0, "2m")]
    [InlineData(1_296_200.0, "23cm")]
    public void LegacyMhzToKhz_LeavesKhzValuesAlone(double stored, string band)
    {
        QsoFrequencyUnits.LegacyMhzToKhz(stored, band).Should().BeNull();
    }

    [Theory]
    [InlineData(14.074, "40m")]   // matches no reading of the stored band: don't guess
    [InlineData(99.9, "20m")]
    public void LegacyMhzToKhz_LeavesValuesThatFitNeitherUnit(double stored, string band)
    {
        QsoFrequencyUnits.LegacyMhzToKhz(stored, band).Should().BeNull();
    }

    [Theory]
    [InlineData(14.074, null, 14_074.0)]
    [InlineData(14.074, "", 14_074.0)]
    [InlineData(14.074, "Unknown", 14_074.0)]
    public void LegacyMhzToKhz_WithoutABand_ConvertsWhenOnlyMhzNamesABand(double stored, string? band, double expectedKhz)
    {
        QsoFrequencyUnits.LegacyMhzToKhz(stored, band).Should().BeApproximately(expectedKhz, 0.0001);
    }

    [Theory]
    [InlineData(14_074.0, null)]
    [InlineData(137.5, null)]
    [InlineData(99.9, null)]
    public void LegacyMhzToKhz_WithoutABand_LeavesEverythingElse(double stored, string? band)
    {
        QsoFrequencyUnits.LegacyMhzToKhz(stored, band).Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.0)]
    [InlineData(-14.074)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void LegacyMhzToKhz_IgnoresMissingAndInvalidValues(double? stored)
    {
        QsoFrequencyUnits.LegacyMhzToKhz(stored, "20m").Should().BeNull();
    }
}

[Trait("Category", "Integration")]
public class QsoFrequencyUnitMigrationTests : IDisposable
{
    private readonly LiteDbTestFixture _fixture = new();
    private readonly LiteQsoRepository _repo;

    public QsoFrequencyUnitMigrationTests()
    {
        _repo = new LiteQsoRepository(_fixture.Context);
    }

    public void Dispose() => _fixture.Dispose();

    private Task<Qso> Add(string call, string band, double? freq, SyncStatus sync = SyncStatus.NotSynced) =>
        _repo.CreateAsync(new Qso
        {
            Callsign = call,
            QsoDate = new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc),
            TimeOn = "120000",
            Band = band,
            Mode = "FT8",
            Frequency = freq,
            QrzSyncStatus = sync,
        });

    [Fact]
    public async Task MigrateAsync_ConvertsOnlyMhzRecords_AndIsIdempotent()
    {
        var legacy = await Add("EI6LF", "20m", 14.0755);
        var current = await Add("W1AW", "40m", 7074.0);
        var lf = await Add("G4ABC", "2190m", 137.5);
        var noFreq = await Add("K1ABC", "20m", null);

        var changed = await QsoFrequencyUnitMigrationService.MigrateAsync(_repo);

        changed.Should().Be(1);
        (await _repo.GetByIdAsync(legacy.Id))!.Frequency.Should().BeApproximately(14_075.5, 0.0001);
        (await _repo.GetByIdAsync(current.Id))!.Frequency.Should().Be(7074.0);
        (await _repo.GetByIdAsync(lf.Id))!.Frequency.Should().Be(137.5);
        (await _repo.GetByIdAsync(noFreq.Id))!.Frequency.Should().BeNull();

        (await QsoFrequencyUnitMigrationService.MigrateAsync(_repo)).Should().Be(0);
    }

    [Fact]
    public async Task MigrateAsync_MarksAQrzSyncedQsoModified_SoQrzGetsTheFix()
    {
        var legacy = await Add("EI6LF", "20m", 14.074, SyncStatus.Synced);

        await QsoFrequencyUnitMigrationService.MigrateAsync(_repo);

        (await _repo.GetByIdAsync(legacy.Id))!.QrzSyncStatus.Should().Be(SyncStatus.Modified);
    }
}
