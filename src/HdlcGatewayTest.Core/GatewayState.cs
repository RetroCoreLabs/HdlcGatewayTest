// GATEWAY STATE - what a STATE_REPLY says the firmware is doing now.
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen

using System.Globalization;
using System.Text;

namespace HdlcGatewayTest.Core;

/// <summary>
/// The firmware's answer to STATE (HDLCGW and XMSGGW from 0.4.0): key=value lines separated by
/// LF, an empty value for "none", words in lower case. The first eight keys mean the same in
/// every firmware (libhdlc control-frames.md, "State"); the TCP keys are HDLCGW's and the node
/// keys XMSGGW's, and a key a firmware does not send reads as empty, 0 or false here. Unknown
/// keys are kept in <see cref="Values"/> so a newer firmware loses nothing.
/// </summary>
public sealed class GatewayState
{
    private readonly Dictionary<string, string> _values = new Dictionary<string, string>(StringComparer.Ordinal);

    private GatewayState(string text)
    {
        Text = text;
        KeyValueLines.Read(text, _values);
    }

    /// <summary>The lines as received.</summary>
    public string Text { get; }

    /// <summary>Whether the firmware uses WiFi at all (key "wifi" is "on").</summary>
    public bool WifiOn => Is("wifi", "on");

    /// <summary>The network it joins; empty when none is set.</summary>
    public string Ssid => Get("ssid");

    /// <summary>off, idle, connecting, connected, no_ssid, failed, lost or disconnected.</summary>
    public string WifiState => Get("wifi_state");

    /// <summary>The board's address; empty when not joined.</summary>
    public string Ip => Get("ip");

    /// <summary>Signal strength in dBm; 0 when not joined.</summary>
    public int Rssi => GetInt("rssi");

    /// <summary>The name the board answers to on the network.</summary>
    public string Hostname => Get("hostname");

    /// <summary>The line's bit rate now.</summary>
    public uint Baud => (uint)GetInt("baud");

    /// <summary>The log level this program set, 0 to 5.</summary>
    public int LogLevel => GetInt("log");

    /// <summary>True when WiFi is joined and the board has an address.</summary>
    public bool IsUp => string.Equals(WifiState, "connected", StringComparison.Ordinal) && Ip.Length > 0;

    /// <summary>HDLCGW: the chip's reason number for the last WiFi disconnect, 0 when none.</summary>
    public int WifiReason => GetInt("wifi_reason");

    /// <summary>HDLCGW: off, server or client; empty on a firmware without a TCP link.</summary>
    public string TcpMode => Get("tcp");

    /// <summary>HDLCGW: the port listened on or dialled, 0 when the TCP link is off.</summary>
    public int TcpPort => GetInt("tcp_port");

    /// <summary>HDLCGW, client mode: the host dialled; else empty.</summary>
    public string TcpHost => Get("tcp_host");

    /// <summary>HDLCGW, server mode: whether the socket is open.</summary>
    public bool TcpListening => Is("tcp_listening", "yes");

    /// <summary>HDLCGW: whether a TCP peer is connected now.</summary>
    public bool TcpConnected => Is("tcp_connected", "yes");

    /// <summary>HDLCGW: the connected peer's address; empty when none.</summary>
    public string TcpPeer => Get("tcp_peer");

    /// <summary>HDLCGW: line frames are copied to the TCP peer.</summary>
    public bool Mirror => Is("mirror", "on");

    /// <summary>HDLCGW: the TCP peer replaces the cable.</summary>
    public bool Wireless => Is("wireless", "on");

    /// <summary>XMSGGW: this board's node number, 0 when not set.</summary>
    public int Node => GetInt("node");

    /// <summary>XMSGGW: whether the link to the machine is up.</summary>
    public bool LinkUp => Is("link", "up");

    /// <summary>XMSGGW: the node at the far end, or null until it is known.</summary>
    public int? PeerNode => _values.TryGetValue("peer", out string? v)
                            && int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out int n)
        ? n
        : null;

    /// <summary>XMSGGW: people on telnet now.</summary>
    public int Users => GetInt("users");

    /// <summary>Every key and value as parsed.</summary>
    public IReadOnlyDictionary<string, string> Values => _values;

    /// <summary>
    /// Whether the firmware sent a key at all.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns>True when present, also with an empty value.</returns>
    public bool Has(string key)
    {
        return _values.ContainsKey(key);
    }

    /// <summary>
    /// Parse a STATE_REPLY payload.
    /// </summary>
    /// <param name="payload">The text.</param>
    /// <param name="state">The result.</param>
    /// <returns>True when at least one key was read.</returns>
    public static bool TryParse(ReadOnlySpan<byte> payload, out GatewayState? state)
    {
        GatewayState s = new GatewayState(Encoding.UTF8.GetString(payload));
        state = s._values.Count > 0 ? s : null;
        return state != null;
    }

    private string Get(string key)
    {
        return _values.TryGetValue(key, out string? value) ? value : string.Empty;
    }

    private bool Is(string key, string word)
    {
        return string.Equals(Get(key), word, StringComparison.Ordinal);
    }

    private int GetInt(string key)
    {
        return int.TryParse(Get(key), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n) ? n : 0;
    }
}
