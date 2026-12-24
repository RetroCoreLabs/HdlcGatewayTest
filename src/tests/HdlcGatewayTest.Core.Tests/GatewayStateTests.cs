// GATEWAY STATE TESTS - the STATE answer of both firmwares, read into its fields.
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen

using System.Text;
using NUnit.Framework;

namespace HdlcGatewayTest.Core.Tests;

[TestFixture]
public sealed class GatewayStateTests
{
    /// <summary>What XMSGGW 0.4.0 answers before its link is up: the common keys, then its own, no "peer".</summary>
    internal const string XmsggwLinkDown =
        "wifi=off\nssid=\nwifi_state=off\nip=\nrssi=0\nhostname=xmsggw\nbaud=307200\nlog=0\nnode=103\nlink=down\nusers=0\n";

    private static GatewayState Parse(string text)
    {
        Assert.That(GatewayState.TryParse(Encoding.UTF8.GetBytes(text), out GatewayState? state), Is.True);
        return state!;
    }

    [Test]
    public void Hdlcgw_EveryKeyIsRead()
    {
        GatewayState s = Parse(FakeGateway.HdlcgwState);

        Assert.That(s.WifiOn, Is.True);
        Assert.That(s.Ssid, Is.EqualTo("My net=5G"), "a network name with a space and an = comes through whole");
        Assert.That(s.WifiState, Is.EqualTo("connected"));
        Assert.That(s.Ip, Is.EqualTo("192.168.1.94"));
        Assert.That(s.Rssi, Is.EqualTo(-72));
        Assert.That(s.Hostname, Is.EqualTo("hdlcgw"));
        Assert.That(s.Baud, Is.EqualTo(307200u));
        Assert.That(s.LogLevel, Is.EqualTo(2));
        Assert.That(s.IsUp, Is.True);
        Assert.That(s.WifiReason, Is.EqualTo(0));
        Assert.That(s.TcpMode, Is.EqualTo("client"));
        Assert.That(s.TcpPort, Is.EqualTo(10362));
        Assert.That(s.TcpHost, Is.EqualTo("192.168.1.180"));
        Assert.That(s.TcpListening, Is.False);
        Assert.That(s.TcpConnected, Is.True);
        Assert.That(s.TcpPeer, Is.EqualTo("192.168.1.180"));
        Assert.That(s.Mirror, Is.False);
        Assert.That(s.Wireless, Is.True);
        Assert.That(s.Text, Is.EqualTo(FakeGateway.HdlcgwState));
    }

    [Test]
    public void Xmsggw_OwnKeys_AndTheOtherFirmwaresKeysReadAsNothing()
    {
        GatewayState s = Parse(XmsggwLinkDown);

        Assert.That(s.WifiOn, Is.False);
        Assert.That(s.WifiState, Is.EqualTo("off"));
        Assert.That(s.IsUp, Is.False);
        Assert.That(s.Rssi, Is.EqualTo(0));
        Assert.That(s.Node, Is.EqualTo(103));
        Assert.That(s.LinkUp, Is.False);
        Assert.That(s.PeerNode, Is.Null, "no peer line until the far node is known");
        Assert.That(s.Users, Is.EqualTo(0));

        Assert.That(s.Has("ssid"), Is.True, "sent, with an empty value");
        Assert.That(s.Has("tcp"), Is.False, "XMSGGW has no TCP link");
        Assert.That(s.TcpMode, Is.EqualTo(string.Empty));
        Assert.That(s.TcpPort, Is.EqualTo(0));
        Assert.That(s.TcpConnected, Is.False);
    }

    [Test]
    public void Xmsggw_LinkUp_NamesThePeer()
    {
        GatewayState s = Parse("wifi=on\nwifi_state=connecting\nip=\nnode=103\nlink=up\npeer=100\nusers=2\n");

        Assert.That(s.LinkUp, Is.True);
        Assert.That(s.PeerNode, Is.EqualTo(100));
        Assert.That(s.Users, Is.EqualTo(2));
        Assert.That(s.IsUp, Is.False, "joining is not joined");
    }

    [Test]
    public void IsUp_NeedsTheWordConnected_AndAnAddress()
    {
        Assert.That(Parse("wifi=on\nwifi_state=connected\nip=10.0.0.7\n").IsUp, Is.True);
        Assert.That(Parse("wifi=on\nwifi_state=connected\nip=\n").IsUp, Is.False);
        Assert.That(Parse("wifi=on\nwifi_state=lost\nip=10.0.0.7\n").IsUp, Is.False);
    }

    [Test]
    public void UnknownKeys_AreKept_AndABadNumberReadsAsZero()
    {
        GatewayState s = Parse("baud=fast\nrssi=-x\nfuture_key=some value\n");

        Assert.That(s.Baud, Is.EqualTo(0u));
        Assert.That(s.Rssi, Is.EqualTo(0));
        Assert.That(s.Values["future_key"], Is.EqualTo("some value"));
    }

    [Test]
    public void NothingToRead_IsNotAState()
    {
        Assert.That(GatewayState.TryParse(ReadOnlySpan<byte>.Empty, out GatewayState? none), Is.False);
        Assert.That(none, Is.Null);
        Assert.That(GatewayState.TryParse(Encoding.UTF8.GetBytes("Unknown command\r\n"), out none), Is.False);
    }
}
