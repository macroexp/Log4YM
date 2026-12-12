using System.Text.Json;
using FluentAssertions;
using Log4YM.Contracts.Models;
using Xunit;

namespace Log4YM.Server.Tests.Tests.Services.Udp;

/// <summary>
/// The settings API (POST/GET /api/settings) uses ASP.NET's web JSON defaults, which have no
/// global enum converter. Integration type and log mode must still travel as readable strings.
/// </summary>
[Trait("Category", "Unit")]
public class UdpIntegrationSettingsSerializationTests
{
    private static readonly JsonSerializerOptions WebOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public void NewSettings_HaveNoIntegrations()
    {
        new UserSettings().UdpIntegrations.Should().BeEmpty();
    }

    [Fact]
    public void Serialize_WritesEnumsAsStrings()
    {
        var settings = new UserSettings();
        settings.UdpIntegrations.Add(new UdpIntegrationConfig
        {
            Id = "abc",
            Name = "Rig 1",
            Wsjtx = new WsjtxOptions { LogMode = WsjtxLogMode.Prefill },
        });

        var json = JsonSerializer.Serialize(settings, WebOptions);

        json.Should().Contain("\"udpIntegrations\":[{");
        json.Should().Contain("\"type\":\"Wsjtx\"");
        json.Should().Contain("\"logMode\":\"Prefill\"");
        json.Should().Contain("\"listenPort\":2237");
    }

    [Theory]
    [InlineData("\"AutoLog\"", WsjtxLogMode.AutoLog)]
    [InlineData("\"Prefill\"", WsjtxLogMode.Prefill)]
    [InlineData("\"prefill\"", WsjtxLogMode.Prefill)]
    public void Deserialize_ReadsWhatTheFrontendSends(string mode, WsjtxLogMode expected)
    {
        var json = "{\"udpIntegrations\":[{\"id\":\"abc\",\"type\":\"Wsjtx\",\"name\":\"Rig 1\",\"enabled\":true," +
                   "\"listenPort\":2238,\"multicastEnabled\":false,\"multicastAddress\":\"224.0.0.1\"," +
                   $"\"forwardTo\":[\"127.0.0.1:2333\"],\"wsjtx\":{{\"logMode\":{mode}}}}}]}}";

        var settings = JsonSerializer.Deserialize<UserSettings>(json, WebOptions)!;

        var integration = settings.UdpIntegrations.Should().ContainSingle().Subject;
        integration.Id.Should().Be("abc");
        integration.Type.Should().Be(UdpIntegrationType.Wsjtx);
        integration.Name.Should().Be("Rig 1");
        integration.Enabled.Should().BeTrue();
        integration.ListenPort.Should().Be(2238);
        integration.ForwardTo.Should().Equal("127.0.0.1:2333");
        integration.Wsjtx!.LogMode.Should().Be(expected);
    }

    [Fact]
    public void Deserialize_MissingSection_GivesEmptyList()
    {
        JsonSerializer.Deserialize<UserSettings>("{\"station\":{}}", WebOptions)!
            .UdpIntegrations.Should().BeEmpty();
    }
}
