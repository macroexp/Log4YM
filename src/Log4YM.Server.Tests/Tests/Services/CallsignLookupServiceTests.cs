using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Log4YM.Server.Services;
using Xunit;

namespace Log4YM.Server.Tests.Tests.Services;

[Trait("Category", "Unit")]
public class CallsignLookupServiceTests
{
    private sealed class FakeTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 12, 20, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly Mock<IQrzService> _qrz = new();
    private readonly FakeTime _time = new();
    private readonly CallsignLookupService _lookup;

    public CallsignLookupServiceTests()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => _qrz.Object);
        _lookup = new CallsignLookupService(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            NullLogger<CallsignLookupService>.Instance, _time);
    }

    private static QrzCallsignInfo Info(string call) => new(call, "Smith", "Robert", null, null, null, null, "FN42",
        42.36, -71.06, null, null, null, null, null, null, null);

    [Fact]
    public async Task Lookup_SecondTime_UsesCache()
    {
        _qrz.Setup(q => q.LookupCallsignAsync("K1ABC")).ReturnsAsync(Info("K1ABC"));

        var first = await _lookup.LookupAsync("K1ABC");
        var second = await _lookup.LookupAsync("k1abc ");

        second.Should().BeSameAs(first);
        _qrz.Verify(q => q.LookupCallsignAsync(It.IsAny<string>()), Times.Once);
    }

    [Fact]
    public async Task Lookup_AfterCacheDuration_AsksQrzAgain()
    {
        _qrz.Setup(q => q.LookupCallsignAsync("K1ABC")).ReturnsAsync(Info("K1ABC"));
        await _lookup.LookupAsync("K1ABC");

        _time.Now += CallsignLookupService.CacheDuration;
        await _lookup.LookupAsync("K1ABC");

        _qrz.Verify(q => q.LookupCallsignAsync("K1ABC"), Times.Exactly(2));
    }

    [Fact]
    public async Task Lookup_NoRecord_IsNotCached()
    {
        // QRZ returns null when it isn't configured too; caching that would hide lookups after setup
        _qrz.Setup(q => q.LookupCallsignAsync("K1ABC")).ReturnsAsync((QrzCallsignInfo?)null);

        (await _lookup.LookupAsync("K1ABC")).Should().BeNull();
        await _lookup.LookupAsync("K1ABC");

        _qrz.Verify(q => q.LookupCallsignAsync("K1ABC"), Times.Exactly(2));
    }

    [Fact]
    public async Task Lookup_Failure_IsNotCached()
    {
        _qrz.SetupSequence(q => q.LookupCallsignAsync("K1ABC"))
            .ThrowsAsync(new HttpRequestException("offline"))
            .ReturnsAsync(Info("K1ABC"));

        var act = () => _lookup.LookupAsync("K1ABC");
        await act.Should().ThrowAsync<HttpRequestException>();

        (await _lookup.LookupAsync("K1ABC")).Should().NotBeNull();
    }

    [Fact]
    public async Task Lookup_SimultaneousRequests_ShareOneQrzRequest()
    {
        // The panel's focus lookup and an auto-log asking at the same moment
        var release = new TaskCompletionSource<QrzCallsignInfo?>();
        _qrz.Setup(q => q.LookupCallsignAsync("K1ABC")).Returns(release.Task);

        var a = _lookup.LookupAsync("K1ABC");
        var b = _lookup.LookupAsync("K1ABC");
        release.SetResult(Info("K1ABC"));

        (await a).Should().BeSameAs(await b);
        _qrz.Verify(q => q.LookupCallsignAsync("K1ABC"), Times.Once);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Lookup_EmptyCallsign_ReturnsNullWithoutAsking(string call)
    {
        (await _lookup.LookupAsync(call)).Should().BeNull();
        _qrz.Verify(q => q.LookupCallsignAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Lookup_ManyCallsigns_StaysBounded()
    {
        _qrz.Setup(q => q.LookupCallsignAsync(It.IsAny<string>())).ReturnsAsync((string c) => Info(c));

        for (var i = 0; i <= CallsignLookupService.MaxEntries; i++)
        {
            _time.Now += TimeSpan.FromMilliseconds(1);
            await _lookup.LookupAsync($"K{i}AA");
        }
        _qrz.Invocations.Clear();

        // The oldest entry was dropped to make room; the newest is still cached
        await _lookup.LookupAsync($"K{CallsignLookupService.MaxEntries}AA");
        await _lookup.LookupAsync("K0AA");
        _qrz.Verify(q => q.LookupCallsignAsync($"K{CallsignLookupService.MaxEntries}AA"), Times.Never);
        _qrz.Verify(q => q.LookupCallsignAsync("K0AA"), Times.Once);
    }
}
