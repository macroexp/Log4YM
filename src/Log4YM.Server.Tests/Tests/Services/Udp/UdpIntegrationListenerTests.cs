using System.Net;
using System.Net.Sockets;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Log4YM.Contracts.Events;
using Log4YM.Contracts.Models;
using Log4YM.Server.Services.Udp;
using Xunit;

namespace Log4YM.Server.Tests.Tests.Services.Udp;

[Trait("Category", "Unit")]
public class UdpIntegrationListenerTests
{
    private static UdpIntegrationConfig Config(Action<UdpIntegrationConfig>? change = null)
    {
        var c = new UdpIntegrationConfig { Id = "a", Name = "WSJT-X", Enabled = true, ListenPort = 2237 };
        change?.Invoke(c);
        return c;
    }

    #region RequiresRestart

    [Fact]
    public void RequiresRestart_SameSocketSettings_IsFalse()
    {
        var next = Config(c =>
        {
            c.Name = "Renamed";
            c.ForwardTo = new List<string> { "127.0.0.1:2238" };
            c.Wsjtx = new WsjtxOptions { LogMode = WsjtxLogMode.Prefill };
        });

        UdpIntegrationListener.RequiresRestart(Config(), next).Should().BeFalse();
    }

    [Theory]
    [InlineData("port")]
    [InlineData("multicast")]
    [InlineData("group")]
    public void RequiresRestart_SocketChange_IsTrue(string what)
    {
        var current = Config(c => c.MulticastAddress = "224.0.0.1");
        var next = Config(c =>
        {
            c.MulticastAddress = "224.0.0.1";
            if (what == "port") c.ListenPort = 2238;
            if (what == "multicast") c.MulticastEnabled = true;
            if (what == "group") c.MulticastAddress = "239.255.0.1";
        });

        UdpIntegrationListener.RequiresRestart(current, next).Should().BeTrue();
    }

    #endregion

    #region Config updates and datagram handling

    [Fact]
    public async Task UpdateConfig_AppliesNewOptionsAndName()
    {
        var protocol = new Mock<IUdpProtocol>();
        await using var listener = new UdpIntegrationListener(Config(), protocol.Object, NullLogger.Instance, _ => Task.CompletedTask);

        listener.UpdateConfig(Config(c => { c.Name = "Rig 2"; c.Wsjtx = new WsjtxOptions { LogMode = WsjtxLogMode.Prefill }; }));

        listener.Config.Name.Should().Be("Rig 2");
        listener.Config.Wsjtx!.LogMode.Should().Be(WsjtxLogMode.Prefill);
        listener.Status.Name.Should().Be("Rig 2");
    }

    [Fact]
    public async Task Config_IsACopy_NotTheCallersObject()
    {
        var original = Config();
        await using var listener = new UdpIntegrationListener(original, new Mock<IUdpProtocol>().Object, NullLogger.Instance, _ => Task.CompletedTask);

        original.Name = "changed elsewhere";
        original.ForwardTo.Add("127.0.0.1:9999");

        listener.Config.Name.Should().Be("WSJT-X");
        listener.Config.ForwardTo.Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessDatagram_PassesItselfAsContext()
    {
        var protocol = new Mock<IUdpProtocol>();
        await using var listener = new UdpIntegrationListener(Config(), protocol.Object, NullLogger.Instance, _ => Task.CompletedTask);
        var data = new byte[] { 1, 2, 3 };

        await listener.ProcessDatagramAsync(data);

        protocol.Verify(p => p.ProcessAsync(listener, data), Times.Once);
    }

    [Fact]
    public async Task ProcessDatagram_ProtocolThrows_DoesNotThrow()
    {
        var protocol = new Mock<IUdpProtocol>();
        protocol.Setup(p => p.ProcessAsync(It.IsAny<IUdpIntegrationContext>(), It.IsAny<byte[]>()))
            .ThrowsAsync(new InvalidOperationException("boom"));
        await using var listener = new UdpIntegrationListener(Config(), protocol.Object, NullLogger.Instance, _ => Task.CompletedTask);

        var act = () => listener.ProcessDatagramAsync(new byte[] { 1 });

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task PublishStatus_SendsCurrentStatus()
    {
        UdpIntegrationStatusEvent? published = null;
        await using var listener = new UdpIntegrationListener(Config(), new Mock<IUdpProtocol>().Object, NullLogger.Instance,
            s => { published = s; return Task.CompletedTask; });

        listener.UpdateStatus(s => s with { ClientId = "WSJT-X" });
        await listener.PublishStatusAsync();

        published!.ClientId.Should().Be("WSJT-X");
        published.IntegrationId.Should().Be("a");
    }

    [Fact]
    public async Task TryStart_InvalidMulticastGroup_ReportsErrorWithoutListening()
    {
        await using var listener = new UdpIntegrationListener(
            Config(c => { c.MulticastEnabled = true; c.MulticastAddress = "192.168.1.1"; c.ListenPort = 0; }),
            new Mock<IUdpProtocol>().Object, NullLogger.Instance, _ => Task.CompletedTask);

        listener.TryStart().Should().BeFalse();

        listener.IsListening.Should().BeFalse();
        listener.Status.ErrorMessage.Should().Contain("multicast");
    }

    #endregion

    #region Forward addresses

    [Fact]
    public void ResolveForwardEndpoints_ParsesHostPort()
    {
        var endpoints = UdpIntegrationListener.ResolveForwardEndpoints(new[] { "127.0.0.1:2238", " 192.168.1.20:2333 " }, 2237);

        endpoints.Should().BeEquivalentTo(new[]
        {
            new IPEndPoint(IPAddress.Loopback, 2238),
            new IPEndPoint(IPAddress.Parse("192.168.1.20"), 2333),
        });
    }

    [Theory]
    [InlineData("")]
    [InlineData("127.0.0.1")]
    [InlineData("127.0.0.1:")]
    [InlineData("127.0.0.1:notaport")]
    [InlineData("127.0.0.1:70000")]
    [InlineData(":2238")]
    public void ResolveForwardEndpoints_SkipsInvalidEntries(string entry)
    {
        UdpIntegrationListener.ResolveForwardEndpoints(new[] { entry }, 2237).Should().BeEmpty();
    }

    [Fact]
    public void ResolveForwardEndpoints_DropsOwnListenPortOnThisMachine()
    {
        // Forwarding to ourselves would bounce every datagram forever
        UdpIntegrationListener.ResolveForwardEndpoints(new[] { "127.0.0.1:2237", "localhost:2237" }, 2237)
            .Should().BeEmpty();
    }

    [Fact]
    public void ResolveForwardEndpoints_ResolvesHostnames()
    {
        UdpIntegrationListener.ResolveForwardEndpoints(new[] { "localhost:2238" }, 2237)
            .Should().ContainSingle().Which.Port.Should().Be(2238);
    }

    [Theory]
    [InlineData("224.0.0.1", true)]
    [InlineData("239.255.0.1", true)]
    [InlineData("223.255.255.255", false)]
    [InlineData("240.0.0.1", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("ff02::1", false)]
    public void IsIPv4Multicast(string address, bool expected)
    {
        UdpIntegrationListener.IsIPv4Multicast(IPAddress.Parse(address)).Should().Be(expected);
    }

    #endregion
}
