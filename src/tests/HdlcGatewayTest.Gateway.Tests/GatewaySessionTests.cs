// GATEWAY SESSION TESTS - connect, probe, command, roles, frame log, bridge and TCP listen with fakes.
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen

using System.Net.Sockets;
using HdlcGatewayTest.Core;
using HdlcGatewayTest.Core.Tests;
using NUnit.Framework;

namespace HdlcGatewayTest.Gateway.Tests;

[TestFixture]
public sealed class GatewaySessionTests
{
    private static byte[] DataFrame(byte address, int length, int seed)
    {
        byte[] frame = new byte[length];
        new Random(seed).NextBytes(frame);
        frame[0] = address;
        frame[1] = 0x00;
        Fcs.Append(frame);
        return frame;
    }

    private static bool WaitUntil(Func<bool> condition, int milliseconds = 2000)
    {
        long deadline = Environment.TickCount64 + milliseconds;
        while (Environment.TickCount64 < deadline)
        {
            if (condition())
            {
                return true;
            }
            Thread.Sleep(5);
        }
        return condition();
    }

    [Test]
    public async Task Connect_Probes_AndCommandsGoFramed_WithConsoleLines()
    {
        using GatewaySessionSet set = new GatewaySessionSet();
        FakeTransport t = new FakeTransport { Name = "FAKE-A" };
        FakeGateway gw = new FakeGateway(t, FakeGateway.Kind.ControlFrames);
        set.Start();

        set.A.Connect(t);

        Assert.That(set.A.State, Is.EqualTo(GatewaySessionState.ControlFrames));
        Assert.That(set.A.Identity!.Name, Is.EqualTo("FAKEGW"));

        string reply = await set.A.SendCommandAsync("BAUD 9600", FrameSource.Console);
        Assert.That(reply, Does.Contain("set to 9600"));
        Assert.That(gw.Baud, Is.EqualTo(9600u));

        List<ConsoleLine> lines = set.A.Console.Since(0);
        int commands = 0;
        int replies = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].Kind == ConsoleLineKind.Command) { commands++; }
            if (lines[i].Kind == ConsoleLineKind.Reply) { replies++; }
        }
        Assert.That(commands, Is.EqualTo(1));
        Assert.That(replies, Is.EqualTo(1));

        // The HELLO and the command and their replies are all in the frame log as control frames.
        List<FrameRecord> frames = set.A.Frames.Since(0);
        Assert.That(frames.Count, Is.EqualTo(4));
        Assert.That(frames[0].IsControl, Is.True);
        Assert.That(frames[0].Sent, Is.True);
        Assert.That(frames[1].IsControl, Is.True);
        Assert.That(frames[1].Sent, Is.False);
    }

    [Test]
    public async Task RunCommand_SaysWhatBecameOfIt_FromTheFirmwaresFlag()
    {
        using GatewaySessionSet set = new GatewaySessionSet();
        FakeTransport t = new FakeTransport();
        FakeGateway gw = new FakeGateway(t, FakeGateway.Kind.ControlFrames) { HelloText = FakeGateway.HelloWithState };
        set.Start();
        set.A.Connect(t);

        GatewayCommandResult done = await set.A.RunCommandAsync("BAUD 9600", FrameSource.Console);
        Assert.That(done.Outcome, Is.EqualTo(GatewayCommandOutcome.Done));
        Assert.That(done.Text, Does.Contain("set to 9600"));

        gw.RefuseBaud = true;
        gw.RefusedBaudText = "Rate set to 9600, but could not be stored.\r\n";
        GatewayCommandResult refused = await set.A.RunCommandAsync("BAUD 9600", FrameSource.Console);
        Assert.That(refused.Outcome, Is.EqualTo(GatewayCommandOutcome.Refused), "the flag decides, not the words");
        Assert.That(refused.Text, Does.Contain("could not be stored"));

        GatewayCommandResult unknownCommand = await set.A.RunCommandAsync("BOGUS", FrameSource.Console);
        Assert.That(unknownCommand.Outcome, Is.EqualTo(GatewayCommandOutcome.Refused));

        t.OnWrite = null;   // the gateway goes away
        GatewayCommandResult silent = await set.A.RunCommandAsync("BAUD 9600", FrameSource.Console, 50);
        Assert.That(silent.Outcome, Is.EqualTo(GatewayCommandOutcome.NoAnswer));
    }

    [Test]
    public async Task RunCommand_OlderFirmware_AnUnmarkedReplyIsUnknown_NotDone()
    {
        using GatewaySessionSet set = new GatewaySessionSet();
        FakeTransport t = new FakeTransport();
        FakeGateway gw = new FakeGateway(t, FakeGateway.Kind.ControlFrames) { RefuseBaudSilently = true };   // caps without "state"
        set.Start();
        set.A.Connect(t);

        GatewayCommandResult r = await set.A.RunCommandAsync("BAUD 9600", FrameSource.Console);
        Assert.That(r.Outcome, Is.EqualTo(GatewayCommandOutcome.Unknown), "this firmware does not mark a refused rate");
        Assert.That(r.Text, Does.Contain("Invalid baud rate"));

        GatewayCommandResult bogus = await set.A.RunCommandAsync("BOGUS", FrameSource.Console);
        Assert.That(bogus.Outcome, Is.EqualTo(GatewayCommandOutcome.Refused), "an unknown command it did mark");
        Assert.That(gw.Baud, Is.EqualTo(38400u));
    }

    [Test]
    public async Task RunCommand_NotConnected_WasNeverSent()
    {
        using GatewaySessionSet set = new GatewaySessionSet();
        set.Start();

        GatewayCommandResult r = await set.A.RunCommandAsync("STAT", FrameSource.Console);
        Assert.That(r.Outcome, Is.EqualTo(GatewayCommandOutcome.NotSent));
        Assert.That(await set.A.SendCommandAsync("STAT", FrameSource.Console), Is.EqualTo(r.Text), "one path, same text");
    }

    [Test]
    public async Task ReadState_AsksTheFirmware_AndLeavesTheConsoleAlone()
    {
        using GatewaySessionSet set = new GatewaySessionSet();
        FakeTransport t = new FakeTransport();
        FakeGateway gw = new FakeGateway(t, FakeGateway.Kind.ControlFrames)
        {
            HelloText = FakeGateway.HelloWithState,
            StateText = FakeGateway.HdlcgwState,
        };
        set.Start();
        set.A.Connect(t);

        GatewayState? state = await set.A.ReadStateAsync(FrameSource.Mcp);

        Assert.That(state, Is.Not.Null);
        Assert.That(state!.Ssid, Is.EqualTo("My net=5G"));
        Assert.That(state.TcpMode, Is.EqualTo("client"));
        Assert.That(gw.Commands, Is.Empty, "no console command was run for it");
        Assert.That(gw.ControlFrames[gw.ControlFrames.Count - 1].Type, Is.EqualTo(ControlFrameType.State));
    }

    [Test]
    public async Task ReadState_OlderFirmware_IsNotAsked_AndTheConsoleSaysWhy()
    {
        using GatewaySessionSet set = new GatewaySessionSet();
        FakeTransport t = new FakeTransport();
        FakeGateway gw = new FakeGateway(t, FakeGateway.Kind.ControlFrames);   // caps=cmd,log,stat
        set.Start();
        set.A.Connect(t);
        int framesBefore = gw.ControlFrames.Count;

        Assert.That(await set.A.ReadStateAsync(FrameSource.Mcp), Is.Null);

        Assert.That(gw.ControlFrames.Count, Is.EqualTo(framesBefore), "nothing was sent");
        List<ConsoleLine> lines = set.A.Console.Since(0);
        Assert.That(lines[lines.Count - 1].Text, Does.Contain("does not answer STATE"));
    }

    [Test]
    public async Task ReadState_NoAnswer_IsNull_AndTheConsoleSaysSo()
    {
        using GatewaySessionSet set = new GatewaySessionSet();
        FakeTransport t = new FakeTransport();
        _ = new FakeGateway(t, FakeGateway.Kind.ControlFrames) { HelloText = FakeGateway.HelloWithState };   // says "state", answers NAK
        set.Start();
        set.A.Connect(t);

        Assert.That(await set.A.ReadStateAsync(FrameSource.Mcp, 200), Is.Null);
        List<ConsoleLine> lines = set.A.Console.Since(0);
        Assert.That(lines[lines.Count - 1].Text, Does.Contain("did not answer STATE (Failed)"));
    }

    [Test]
    public async Task ReadState_RaisesStateRead_WithTheStateThatWasRead()
    {
        using GatewaySessionSet set = new GatewaySessionSet();
        FakeTransport t = new FakeTransport();
        _ = new FakeGateway(t, FakeGateway.Kind.ControlFrames)
        {
            HelloText = FakeGateway.HelloWithState,
            StateText = FakeGateway.HdlcgwState,
        };
        set.Start();
        set.A.Connect(t);
        int raised = 0;
        GatewaySession? from = null;
        GatewayState? heard = null;
        set.A.StateRead += (session, state) =>
        {
            raised++;
            from = session;
            heard = state;
        };

        GatewayState? returned = await set.A.ReadStateAsync(FrameSource.Mcp);

        Assert.That(returned, Is.Not.Null);
        Assert.That(raised, Is.EqualTo(1), "once per answer");
        Assert.That(from, Is.SameAs(set.A));
        Assert.That(heard, Is.SameAs(returned), "listeners get the very state the caller gets");
        Assert.That(heard!.Ip, Is.EqualTo("192.168.1.94"));
    }

    [Test]
    public async Task ReadState_NotListed_LeavesFrameListAndConsoleAlone_AndCountsTheFrames()
    {
        using GatewaySessionSet set = new GatewaySessionSet();
        FakeTransport t = new FakeTransport();
        FakeGateway gw = new FakeGateway(t, FakeGateway.Kind.ControlFrames)
        {
            HelloText = FakeGateway.HelloWithState,
            StateText = FakeGateway.HdlcgwState,
        };
        set.Start();
        set.A.Connect(t);
        int raised = 0;
        set.A.StateRead += (_, _) => raised++;
        int framesBefore = set.A.Frames.Since(0).Count;
        int linesBefore = set.A.Console.Since(0).Count;

        // The window's own read: answered and heard by everyone, but written nowhere.
        GatewayState? quiet = await set.A.ReadStateAsync(FrameSource.Console, listed: false);

        Assert.That(quiet, Is.Not.Null);
        Assert.That(quiet!.Ssid, Is.EqualTo("My net=5G"));
        Assert.That(raised, Is.EqualTo(1));
        Assert.That(gw.StateRequests, Is.EqualTo(1), "the frame did go out");
        Assert.That(set.A.Frames.Since(0).Count, Is.EqualTo(framesBefore), "neither STATE nor its answer is in the frame list");
        Assert.That(set.A.Console.Since(0).Count, Is.EqualTo(linesBefore));
        Assert.That(set.A.StateFramesNotListed, Is.EqualTo(2), "STATE and STATE_REPLY, counted");

        // A read someone asked for once is listed as before, both frames.
        Assert.That(await set.A.ReadStateAsync(FrameSource.Mcp), Is.Not.Null);
        Assert.That(set.A.Frames.Since(0).Count, Is.EqualTo(framesBefore + 2));
        Assert.That(set.A.StateFramesNotListed, Is.EqualTo(2));

        // Other control frames are listed while unlisted reads go on.
        await set.A.SendCommandAsync("STAT", FrameSource.Mcp);
        int afterCommand = set.A.Frames.Since(0).Count;
        Assert.That(afterCommand, Is.GreaterThan(framesBefore + 2));
        Assert.That(await set.A.ReadStateAsync(FrameSource.Console, listed: false), Is.Not.Null);
        await set.A.SendCommandAsync("STAT", FrameSource.Mcp);
        Assert.That(set.A.Frames.Since(0).Count, Is.EqualTo(afterCommand + (afterCommand - (framesBefore + 2))),
                    "the second STAT is listed in full after an unlisted read");
        Assert.That(set.A.StateFramesNotListed, Is.EqualTo(4));
    }

    [Test]
    public async Task ReadState_NotListed_ThatFails_WritesNoConsoleLine_AndNoFrame()
    {
        using GatewaySessionSet set = new GatewaySessionSet();
        FakeTransport t = new FakeTransport();
        FakeGateway gw = new FakeGateway(t, FakeGateway.Kind.ControlFrames) { HelloText = FakeGateway.HelloWithState };   // says "state", answers NAK
        set.Start();

        int lines = set.A.Console.Since(0).Count;
        Assert.That(await set.A.ReadStateAsync(FrameSource.Console, listed: false), Is.Null, "not connected");
        Assert.That(set.A.Console.Since(0).Count, Is.EqualTo(lines));

        set.A.Connect(t);
        lines = set.A.Console.Since(0).Count;
        int frames = set.A.Frames.Since(0).Count;
        Assert.That(await set.A.ReadStateAsync(FrameSource.Console, 200, listed: false), Is.Null, "refused with NAK");
        Assert.That(set.A.Console.Since(0).Count, Is.EqualTo(lines), "the pane says it in its State area, once");
        Assert.That(set.A.Frames.Since(0).Count, Is.EqualTo(frames), "STATE and the NAK are not listed");
        Assert.That(set.A.StateFramesNotListed, Is.EqualTo(2));

        t.OnWrite = null;   // the gateway goes away
        Assert.That(await set.A.ReadStateAsync(FrameSource.Console, 50, listed: false), Is.Null, "no answer in time");
        Assert.That(set.A.Console.Since(0).Count, Is.EqualTo(lines));
        Assert.That(set.A.Frames.Since(0).Count, Is.EqualTo(frames));

        // The same failures told when someone asked.
        Assert.That(await set.A.ReadStateAsync(FrameSource.Mcp, 50), Is.Null);
        Assert.That(set.A.Console.Since(0).Count, Is.EqualTo(lines + 1));
        Assert.That(set.A.Frames.Since(0).Count, Is.EqualTo(frames + 1), "the STATE frame that got no answer");
    }

    [Test]
    public async Task ReadState_ThatFails_DoesNotRaiseStateRead()
    {
        using GatewaySessionSet set = new GatewaySessionSet();
        FakeTransport t = new FakeTransport();
        FakeGateway gw = new FakeGateway(t, FakeGateway.Kind.ControlFrames) { HelloText = FakeGateway.HelloWithState };   // says "state", answers NAK
        set.Start();
        int raised = 0;
        set.A.StateRead += (_, _) => raised++;

        Assert.That(await set.A.ReadStateAsync(FrameSource.Mcp), Is.Null, "not connected");
        set.A.Connect(t);
        Assert.That(await set.A.ReadStateAsync(FrameSource.Mcp, 200), Is.Null, "refused with NAK");
        gw.StateText = "\n\n";
        Assert.That(await set.A.ReadStateAsync(FrameSource.Mcp, 200), Is.Null, "an answer without one key");
        t.OnWrite = null;   // the gateway goes away
        Assert.That(await set.A.ReadStateAsync(FrameSource.Mcp, 50), Is.Null, "no answer in time");

        Assert.That(raised, Is.EqualTo(0));
    }

    [Test]
    public async Task ReadState_DuringTheTrafficTest_SendsNothing_AndTheConsoleSaysWhy()
    {
        using GatewaySessionSet set = new GatewaySessionSet();
        FakeTransport t = new FakeTransport();
        FakeGateway gw = new FakeGateway(t, FakeGateway.Kind.ControlFrames)
        {
            HelloText = FakeGateway.HelloWithState,
            StateText = FakeGateway.HdlcgwState,
        };
        set.Start();
        set.A.Connect(t);
        int raised = 0;
        set.A.StateRead += (_, _) => raised++;
        TrafficTestSettings settings = new TrafficTestSettings
        {
            Rates = new uint[] { 38400 },
            SecondsPerRate = 1,
            FrameLength = 32,
            WindowBytes = 300,
            TimeoutSeconds = 1,
            Path = TrafficTestPath.LoopbackA,
        };

        Task<bool> run = set.RunTrafficTestAsync(settings, new Recorder());
        Assert.That(set.A.InTrafficTest, Is.True, "the test owns the link from the moment it is started");
        GatewayState? during = await set.A.ReadStateAsync(FrameSource.Mcp);
        int noticeAt = set.A.Console.Since(0).FindLastIndex(l => l.Text.Contains("not read while the traffic test runs"));
        await run;

        Assert.That(during, Is.Null);
        Assert.That(noticeAt, Is.GreaterThanOrEqualTo(0), "the console says why nothing was read");
        Assert.That(gw.StateRequests, Is.EqualTo(0), "no STATE frame went out in between the test's frames");
        Assert.That(raised, Is.EqualTo(0));

        // With the test over the same call is answered again.
        Assert.That(await set.A.ReadStateAsync(FrameSource.Mcp), Is.Not.Null);
        Assert.That(gw.StateRequests, Is.EqualTo(1));
    }

    [Test]
    public async Task LegacyFirmware_UsesTextConsole()
    {
        using GatewaySessionSet set = new GatewaySessionSet();
        FakeTransport t = new FakeTransport();
        FakeGateway gw = new FakeGateway(t, FakeGateway.Kind.TextConsoleOnly);
        set.Start();

        set.A.Connect(t, tryConsole: true);
        Assert.That(set.A.State, Is.EqualTo(GatewaySessionState.TextConsole));

        string reply = await set.A.SendCommandAsync("BAUD 19200", FrameSource.Mcp);
        Assert.That(reply, Does.Contain("set to 19200"));
        Assert.That(gw.Baud, Is.EqualTo(19200u));

        // The text console has no word for "not carried out": a prompt came back, no more is known.
        GatewayCommandResult r = await set.A.RunCommandAsync("BAUD 9600", FrameSource.Mcp);
        Assert.That(r.Outcome, Is.EqualTo(GatewayCommandOutcome.Unknown));
        Assert.That(await set.A.ReadStateAsync(FrameSource.Mcp), Is.Null);
    }

    [Test]
    public void Echo_SendsReceivedFramesBack_AndListsBoth()
    {
        using GatewaySessionSet set = new GatewaySessionSet();
        FakeTransport t = new FakeTransport();
        _ = new FakeGateway(t, FakeGateway.Kind.ControlFrames);
        set.Start();
        set.A.Connect(t);
        set.A.Role = GatewayRole.Echo;
        int writesBefore = t.WrittenBlocks.Count;

        byte[] frame = DataFrame(0x01, 20, 3);
        t.InjectFrame(frame);           // "the line delivered a frame"

        Assert.That(WaitUntil(() => t.WrittenBlocks.Count > writesBefore), Is.True, "echoed within 2 s");
        // The fake loops the echo back, so this is an echo storm from here on; stop it before
        // reading the log, otherwise the records keep moving.
        set.A.Role = GatewayRole.Console;
        List<FrameRecord> frames = set.A.Frames.Since(0);
        FrameRecord? rx = null;
        FrameRecord? tx = null;
        for (int i = 0; i < frames.Count && tx == null; i++)
        {
            if (frames[i].FcsGood && !frames[i].Sent && rx == null)
            {
                rx = frames[i];
            }
            else if (frames[i].FcsGood && frames[i].Sent && rx != null)
            {
                tx = frames[i];
            }
        }
        Assert.That(rx, Is.Not.Null);
        Assert.That(tx, Is.Not.Null);
        Assert.That(rx!.Source, Is.EqualTo(FrameSource.Serial));
        Assert.That(rx.Bytes, Is.EqualTo(frame));
        Assert.That(tx!.Source, Is.EqualTo(FrameSource.Echo));
        Assert.That(tx.Bytes, Is.EqualTo(frame));
    }

    [Test]
    public void Bridge_ForwardsBetweenPanes_BothWays()
    {
        using GatewaySessionSet set = new GatewaySessionSet();
        FakeTransport ta = new FakeTransport { Name = "A" };
        FakeTransport tb = new FakeTransport { Name = "B" };
        _ = new FakeGateway(ta, FakeGateway.Kind.ControlFrames);
        _ = new FakeGateway(tb, FakeGateway.Kind.ControlFrames);
        set.Start();
        set.A.Connect(ta);
        set.B.Connect(tb);
        set.SetBridge(true);
        Assert.That(set.A.Role, Is.EqualTo(GatewayRole.Bridge));
        Assert.That(set.B.Role, Is.EqualTo(GatewayRole.Bridge));
        int aWrites = ta.WrittenBlocks.Count;
        int bWrites = tb.WrittenBlocks.Count;

        byte[] toB = DataFrame(0xA1, 30, 4);
        byte[] toA = DataFrame(0xB2, 40, 5);
        ta.InjectFrame(toB);
        tb.InjectFrame(toA);

        Assert.That(WaitUntil(() => tb.WrittenBlocks.Count > bWrites && ta.WrittenBlocks.Count > aWrites), Is.True);
        // The fakes loop every frame back, so the bridged frames ping-pong between the panes from
        // here on; stop that before reading the logs, then look the records up by content.
        set.SetBridge(false);
        Assert.That(FindSent(set.B.Frames, FrameSource.Bridge, toB), Is.Not.Null, "A's frame went out on B as Bridge");
        Assert.That(FindSent(set.A.Frames, FrameSource.Bridge, toA), Is.Not.Null, "B's frame went out on A as Bridge");

        Assert.That(set.A.Role, Is.EqualTo(GatewayRole.Console));
        Assert.That(set.A.Peer, Is.Null);
    }

    [Test]
    public void TcpListen_ForwardsPeerFramesToSerial_AndSerialToPeer()
    {
        using GatewaySessionSet set = new GatewaySessionSet();
        FakeTransport t = new FakeTransport();
        _ = new FakeGateway(t, FakeGateway.Kind.ControlFrames);
        set.Start();
        set.A.Connect(t);

        int port = FreePort();
        Assert.That(set.TryStartTcpListen(set.A, port, out string? error), Is.True, error);
        Assert.That(set.A.Role, Is.EqualTo(GatewayRole.TcpListen));
        Assert.That(set.TryStartTcpListen(set.B, port, out error), Is.False, "same port refused");
        Assert.That(error, Does.Contain("different ports"));

        using TcpClient peer = new TcpClient();
        peer.Connect("127.0.0.1", port);
        NetworkStream stream = peer.GetStream();
        Assert.That(WaitUntil(() => set.A.TcpPeer != null), Is.True);

        // nd100x sends a frame: it must go out on the serial port.
        int writesBefore = t.WrittenBlocks.Count;
        byte[] fromPeer = DataFrame(0x01, 24, 6);
        byte[] stuffed = new byte[ByteFrame.MaxEncodedLength(fromPeer.Length)];
        int n = ByteFrame.Encode(fromPeer, stuffed);
        stream.Write(stuffed, 0, n);
        Assert.That(WaitUntil(() => t.WrittenBlocks.Count > writesBefore), Is.True);
        FrameRecord? rxTcp = FindReceived(set.A.Frames, FrameSource.Tcp, fromPeer);
        Assert.That(rxTcp, Is.Not.Null, "listed as received from the TCP peer");
        Assert.That(FindSent(set.A.Frames, FrameSource.Tcp, fromPeer), Is.Not.Null, "listed as sent to the line for the TCP peer");

        // The line delivers a frame: it must reach the TCP peer, byte-stuffed. (The fake gateway
        // also loops the peer's own frame back onto the "line", so that one arrives first.)
        byte[] fromLine = DataFrame(0x03, 16, 7);
        t.InjectFrame(fromLine);
        byte[] rx = new byte[256];
        ByteFrameDecoder dec = new ByteFrameDecoder();
        bool got = false;
        peer.ReceiveTimeout = 2000;
        int framesSeen = 0;
        while (!got && framesSeen < 10)
        {
            int r = stream.Read(rx, 0, rx.Length);
            Assert.That(r, Is.GreaterThan(0));
            for (int i = 0; i < r && !got; i++)
            {
                if (dec.Feed(rx[i]))
                {
                    framesSeen++;
                    got = dec.Frame.SequenceEqual(fromLine);
                }
            }
        }
        Assert.That(got, Is.True, "the line's frame reached the TCP peer");

        set.A.StopTcpListen();
        Assert.That(set.A.TcpPort, Is.EqualTo(0));
        Assert.That(set.A.Role, Is.EqualTo(GatewayRole.Console));
    }

    [Test]
    public void TcpClient_ConnectsOut_ForwardsLineFramesToServer_AndServerFramesToLine()
    {
        using GatewaySessionSet set = new GatewaySessionSet();
        FakeTransport t = new FakeTransport();
        _ = new FakeGateway(t, FakeGateway.Kind.ControlFrames);
        set.Start();
        set.A.Connect(t);

        // The "emulator": a server that listens, as nd100x does.
        TcpListener server = new TcpListener(System.Net.IPAddress.Loopback, 0);
        server.Start();
        try
        {
            int port = ((System.Net.IPEndPoint)server.LocalEndpoint).Port;
            Assert.That(set.A.StartTcpClient("127.0.0.1", port, out string? error), Is.True, error);
            Assert.That(set.A.Role, Is.EqualTo(GatewayRole.TcpClient));
            using TcpClient accepted = server.AcceptTcpClient();
            accepted.ReceiveTimeout = 2000;
            NetworkStream stream = accepted.GetStream();

            // A frame arrives on the line: it must reach the server, byte-stuffed and unchanged.
            byte[] fromLine = DataFrame(0x03, 16, 7);
            t.InjectFrame(fromLine);
            byte[] rx = new byte[256];
            ByteFrameDecoder dec = new ByteFrameDecoder();
            bool got = false;
            int seen = 0;
            while (!got && seen < 10)
            {
                int r = stream.Read(rx, 0, rx.Length);
                Assert.That(r, Is.GreaterThan(0));
                for (int i = 0; i < r && !got; i++)
                {
                    if (dec.Feed(rx[i]))
                    {
                        seen++;
                        got = dec.Frame.SequenceEqual(fromLine);
                    }
                }
            }
            Assert.That(got, Is.True, "the line's frame reached the server");

            // The server sends a frame: it must go out on the line.
            int writesBefore = t.WrittenBlocks.Count;
            byte[] fromServer = DataFrame(0x01, 24, 6);
            byte[] stuffed = new byte[ByteFrame.MaxEncodedLength(fromServer.Length)];
            int n = ByteFrame.Encode(fromServer, stuffed);
            stream.Write(stuffed, 0, n);
            Assert.That(WaitUntil(() => t.WrittenBlocks.Count > writesBefore), Is.True);
            Assert.That(FindReceived(set.A.Frames, FrameSource.Tcp, fromServer), Is.Not.Null, "listed as received from the server");

            set.A.StopTcpListen();
            Assert.That(set.A.Role, Is.EqualTo(GatewayRole.Console));
        }
        finally
        {
            server.Stop();
        }
    }

    [Test]
    public void TcpClient_NobodyListening_FailsWithAMessage_AndKeepsTheRole()
    {
        using GatewaySessionSet set = new GatewaySessionSet();
        FakeTransport t = new FakeTransport();
        _ = new FakeGateway(t, FakeGateway.Kind.ControlFrames);
        set.Start();
        set.A.Connect(t);

        Assert.That(set.A.StartTcpClient("127.0.0.1", FreePort(), out string? error), Is.False);
        Assert.That(error, Does.Contain("127.0.0.1"));
        Assert.That(set.A.Role, Is.EqualTo(GatewayRole.Console));
    }

    [Test]
    public void SendRawFrame_AddsFcsWhenAsked_AndListsIt()
    {
        using GatewaySessionSet set = new GatewaySessionSet();
        FakeTransport t = new FakeTransport();
        _ = new FakeGateway(t, FakeGateway.Kind.ControlFrames);
        set.Start();
        set.A.Connect(t);
        set.A.Role = GatewayRole.Free;

        Assert.That(set.A.SendRawFrame(new byte[] { 0x01, 0x3F }, true, FrameSource.Console), Is.True);
        List<FrameRecord> frames = set.A.Frames.Since(0);
        FrameRecord tx = frames[frames.Count - 1];
        Assert.That(tx.Bytes.Length, Is.EqualTo(4));
        Assert.That(tx.FcsGood, Is.True);
        Assert.That(tx.Source, Is.EqualTo(FrameSource.Console));
        Assert.That(tx.Control!.Value.Name, Is.EqualTo("SABM"));
        Assert.That(tx.Summary(), Does.Contain("SABM"));
        Assert.That(tx.Describe(), Does.Contain("[OK]"));
    }

    [Test]
    public async Task TrafficTest_BorrowsTheLink_ThenHandlersComeBack()
    {
        using GatewaySessionSet set = new GatewaySessionSet();
        FakeTransport t = new FakeTransport();
        _ = new FakeGateway(t, FakeGateway.Kind.ControlFrames);
        set.Start();
        set.A.Connect(t);
        TrafficTestSettings settings = new TrafficTestSettings
        {
            Rates = new uint[] { 38400 }, SecondsPerRate = 1, FrameLength = 32, WindowBytes = 300, TimeoutSeconds = 1,
        };
        Recorder rec = new Recorder();

        settings.Path = TrafficTestPath.LoopbackA;
        bool passed = await set.RunTrafficTestAsync(settings, rec);

        Assert.That(passed, Is.True);
        Assert.That(set.TestRunning, Is.False);
        Assert.That(set.A.InTrafficTest, Is.False);
        // Traffic frames are counted, not listed (the listing cost 8.5 s of GC pauses a minute on
        // the bench, 2026-11-09); the control frames of the probe and BAUD are still in the list.
        Assert.That(set.A.FramesNotListedDuringTest, Is.GreaterThan(10), "the traffic frames were seen and counted");
        Assert.That(set.A.Frames.Total, Is.LessThan(set.A.FramesNotListedDuringTest), "but not listed");

        // Echo still works afterwards: the session's handlers are back.
        set.A.Role = GatewayRole.Echo;
        int writes = t.WrittenBlocks.Count;
        t.InjectFrame(DataFrame(0x01, 12, 9));
        Assert.That(WaitUntil(() => t.WrittenBlocks.Count > writes), Is.True);
        set.A.Role = GatewayRole.Console;   // end the echo storm the fake's loopback makes
    }

    [Test]
    public async Task FramesOnlyEndpoint_SkipsHello_ListsFrames_RefusesCommands()
    {
        using GatewaySessionSet set = new GatewaySessionSet();
        FakeTransport t = new FakeTransport { Name = "hdlcgw.local:1362", FramesOnly = true };
        set.Start();

        set.A.Connect(t);

        Assert.That(set.A.State, Is.EqualTo(GatewaySessionState.FramesOnly));
        Assert.That(t.WrittenBlocks.Count, Is.EqualTo(0), "no HELLO went out onto the frames-only link");
        byte[] frame = DataFrame(0x01, 20, 12);
        t.InjectFrame(frame);
        Assert.That(WaitUntil(() => set.A.Frames.Total > 0), Is.True);
        Assert.That(set.A.Frames.Since(0)[0].Bytes, Is.EqualTo(frame));
        Assert.That(set.A.Frames.Since(0)[0].Source, Is.EqualTo(FrameSource.Tcp), "a TCP pane labels its frames Tcp");

        string reply = await set.A.SendCommandAsync("STAT", FrameSource.Console);
        Assert.That(reply, Does.Contain("frames only"));
        Assert.That(t.WrittenBlocks.Count, Is.EqualTo(0), "the command was not sent either");

        Assert.That(set.A.SendRawFrame(new byte[] { 0x01, 0x3F }, true, FrameSource.Console), Is.True);
        Assert.That(t.WrittenBlocks.Count, Is.EqualTo(1), "raw frames do go out");
    }

    [Test]
    public void MirroredLineFrames_BetweenEvents_AreListedOnTheUsbPane()
    {
        // Replay of what the HDLCGW session captured on the raw USB stream with MIRROR ON
        // (2026-11-08): EVENT LineRxActive, three stuffed data frames 7E 7D 21 7D 23 48 49 62 58 7E,
        // EVENT LineRxIdle, with a framed STAT reply arriving in the middle as it did live.
        using GatewaySessionSet set = new GatewaySessionSet();
        FakeTransport t = new FakeTransport { Name = "COM10" };
        FakeGateway gw = new FakeGateway(t, FakeGateway.Kind.ControlFrames);
        set.Start();
        set.A.Connect(t);
        Assert.That(set.A.State, Is.EqualTo(GatewaySessionState.ControlFrames));
        long framesBefore = set.A.Frames.Total;

        byte[] stuffed = { 0x7E, 0x7D, 0x21, 0x7D, 0x23, 0x48, 0x49, 0x62, 0x58, 0x7E };
        t.InjectControl(ControlFrameType.Event, 0, 0, new byte[] { 3, (byte)'l', (byte)'i', (byte)'n', (byte)'e' });
        t.Inject(stuffed);
        t.Inject(stuffed);
        Task<string> stat = set.A.SendCommandAsync("STAT", FrameSource.Console);
        t.Inject(stuffed);
        t.InjectControl(ControlFrameType.Event, 0, 0, new byte[] { 4 });
        Assert.That(stat.Wait(3000), Is.True);
        Assert.That(stat.Result, Does.Contain("HDLC frames"));

        Assert.That(WaitUntil(() => set.A.Frames.Total >= framesBefore + 3), Is.True, "three data frames listed");
        List<FrameRecord> frames = set.A.Frames.Since(framesBefore);
        int data = 0;
        for (int i = 0; i < frames.Count; i++)
        {
            if (!frames[i].IsControl && !frames[i].Sent)
            {
                data++;
                Assert.That(frames[i].FcsGood, Is.True);
                Assert.That(frames[i].Bytes, Is.EqualTo(new byte[] { 0x01, 0x03, 0x48, 0x49, 0x62, 0x58 }));
                Assert.That(frames[i].Source, Is.EqualTo(FrameSource.Serial));
            }
        }
        Assert.That(data, Is.EqualTo(3));
        List<ConsoleLine> lines = set.A.Console.Since(0);
        int events = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].Kind == ConsoleLineKind.Event) { events++; }
        }
        Assert.That(events, Is.EqualTo(2));
    }

    [Test]
    public void Router_Table()
    {
        Assert.That(FrameRouter.Route(GatewayRole.Console, FrameSource.Serial), Is.EqualTo(FrameDestinations.None));
        Assert.That(FrameRouter.Route(GatewayRole.Free, FrameSource.Serial), Is.EqualTo(FrameDestinations.None));
        Assert.That(FrameRouter.Route(GatewayRole.Echo, FrameSource.Serial), Is.EqualTo(FrameDestinations.OwnSerial));
        Assert.That(FrameRouter.Route(GatewayRole.Echo, FrameSource.Tcp), Is.EqualTo(FrameDestinations.None));
        Assert.That(FrameRouter.Route(GatewayRole.Bridge, FrameSource.Serial), Is.EqualTo(FrameDestinations.PeerSerial));
        Assert.That(FrameRouter.Route(GatewayRole.TcpListen, FrameSource.Serial), Is.EqualTo(FrameDestinations.OwnTcp));
        Assert.That(FrameRouter.Route(GatewayRole.TcpListen, FrameSource.Tcp), Is.EqualTo(FrameDestinations.OwnSerial));
    }

    [Test]
    public void Logs_KeepSequenceNumbers_AndSinceWorks()
    {
        ConsoleLog log = new ConsoleLog(16);
        for (int i = 0; i < 40; i++)
        {
            log.Add(ConsoleLineKind.Reply, "line " + i);
        }
        Assert.That(log.Total, Is.EqualTo(40));
        List<ConsoleLine> all = log.Since(0);
        Assert.That(all.Count, Is.EqualTo(16));
        Assert.That(all[0].Sequence, Is.EqualTo(25));
        Assert.That(all[15].Text, Is.EqualTo("line 39"));
        Assert.That(log.Since(38).Count, Is.EqualTo(2));
        Assert.That(log.Since(40).Count, Is.EqualTo(0));

        FrameLog frames = new FrameLog(16);
        frames.Add(false, FrameSource.Serial, new byte[] { 0x01, 0x3F, 0xEB, 0xDF });
        Assert.That(frames.Since(0)[0].FcsGood, Is.True);
        Assert.That(frames.Since(0)[0].HexDump(), Does.Contain("01 3F EB DF"));
    }

    private static FrameRecord? FindSent(FrameLog log, FrameSource source, byte[] bytes)
    {
        List<FrameRecord> frames = log.Since(0);
        for (int i = 0; i < frames.Count; i++)
        {
            if (frames[i].Sent && frames[i].Source == source && frames[i].Bytes.AsSpan().SequenceEqual(bytes))
            {
                return frames[i];
            }
        }
        return null;
    }

    private static FrameRecord? FindReceived(FrameLog log, FrameSource source, byte[] bytes)
    {
        List<FrameRecord> frames = log.Since(0);
        for (int i = 0; i < frames.Count; i++)
        {
            if (!frames[i].Sent && frames[i].Source == source && frames[i].Bytes.AsSpan().SequenceEqual(bytes))
            {
                return frames[i];
            }
        }
        return null;
    }

    private static int FreePort()
    {
        System.Net.Sockets.TcpListener l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        int port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private sealed class Recorder : ITrafficTestObserver
    {
        public void Message(string text) { }
        public void Status(uint rate, TrafficDirection[] directions, long elapsedTicks, bool done) { }
        public void RateFinished(RateResult result) { }
    }
}
