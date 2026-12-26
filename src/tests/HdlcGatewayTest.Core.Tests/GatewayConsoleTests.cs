// GATEWAY CONSOLE TESTS - replies find their request, chunks assemble, unsolicited frames go elsewhere.
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen

using System.Text;
using NUnit.Framework;

namespace HdlcGatewayTest.Core.Tests;

[TestFixture]
public sealed class GatewayConsoleTests
{
    /// <summary>A channel whose writes are captured and whose input can be injected as frames.</summary>
    private sealed class Harness
    {
        public readonly List<byte[]> Sent = new List<byte[]>();
        public readonly GatewayChannel Channel;
        public readonly GatewayConsole Console;

        public Harness()
        {
            Channel = new GatewayChannel(b => Sent.Add(b.ToArray()));
            Console = new GatewayConsole(Channel);
        }

        /// <summary>Decode the last frame the console sent.</summary>
        public ControlFrameHeader LastSentHeader(out string payloadText)
        {
            ByteFrameDecoder dec = new ByteFrameDecoder();
            byte[] w = Sent[Sent.Count - 1];
            for (int i = 0; i < w.Length; i++)
            {
                if (dec.Feed(w[i]))
                {
                    Assert.That(ControlFrame.TryDecode(dec.Frame, out ControlFrameHeader h, out ReadOnlySpan<byte> p), Is.True);
                    payloadText = Encoding.UTF8.GetString(p);
                    return h;
                }
            }
            Assert.Fail("no frame in the last write");
            payloadText = "";
            return default;
        }

        /// <summary>Inject a control frame from the "firmware".</summary>
        public void Inject(ControlFrameType type, byte id, byte flags, byte[] payload)
        {
            byte[] frame = new byte[payload.Length + ControlFrame.Overhead];
            ControlFrame.Encode(type, id, flags, payload, frame);
            byte[] stuffed = new byte[ByteFrame.MaxEncodedLength(frame.Length)];
            int n = ByteFrame.Encode(frame, stuffed);
            Channel.Feed(new ReadOnlySpan<byte>(stuffed, 0, n));
        }

        public void InjectReply(byte id, int chunk, bool last, bool error, string text)
        {
            byte flags = (byte)(chunk << ControlFrame.ChunkShift);
            if (last) { flags |= (byte)ControlFrameFlags.Last; }
            if (error) { flags |= (byte)ControlFrameFlags.Error; }
            Inject(ControlFrameType.Reply, id, flags, Encoding.UTF8.GetBytes(text));
        }
    }

    [Test]
    public void SendCommand_SendsCommandFrame_AndAssemblesThreeChunks()
    {
        Harness h = new Harness();
        ControlRequest req = h.Console.SendCommand("STAT");
        ControlFrameHeader sent = h.LastSentHeader(out string text);
        Assert.That(sent.Type, Is.EqualTo(ControlFrameType.Command));
        Assert.That(sent.Id, Is.EqualTo(req.Id));
        Assert.That(text, Is.EqualTo("STAT"));
        Assert.That(req.State, Is.EqualTo(ControlRequestState.Pending));

        h.InjectReply(req.Id, 0, false, false, "line one\r\n");
        h.InjectReply(req.Id, 1, false, false, "line two\r\n");
        Assert.That(req.State, Is.EqualTo(ControlRequestState.Pending));
        h.InjectReply(req.Id, 2, true, false, "");

        Assert.That(req.State, Is.EqualTo(ControlRequestState.Completed));
        Assert.That(req.Text, Is.EqualTo("line one\r\nline two\r\n"));
        Assert.That(req.Wait(10), Is.EqualTo(ControlRequestState.Completed));
    }

    [Test]
    public void MissingChunk_EndsIncomplete()
    {
        Harness h = new Harness();
        ControlRequest req = h.Console.SendCommand("HELP");
        h.InjectReply(req.Id, 0, false, false, "a");
        h.InjectReply(req.Id, 2, true, false, "c");     // chunk 1 was lost on the USB path
        Assert.That(req.State, Is.EqualTo(ControlRequestState.Incomplete));
        Assert.That(req.Text, Is.EqualTo("ac"));
    }

    [Test]
    public void ErrorFlag_AndNak_EndFailed()
    {
        Harness h = new Harness();
        ControlRequest bad = h.Console.SendCommand("FOO");
        h.InjectReply(bad.Id, 0, true, true, "Unknown command 'FOO'.");
        Assert.That(bad.State, Is.EqualTo(ControlRequestState.Failed));
        Assert.That(bad.Text, Does.Contain("Unknown command"));

        ControlRequest nak = h.Console.SetLogLevel(LogLevel.Trace);
        h.Inject(ControlFrameType.Nak, nak.Id, 0x01, new byte[] { (byte)NakReason.BadLength });
        Assert.That(nak.State, Is.EqualTo(ControlRequestState.Failed));
        Assert.That(nak.Nak, Is.EqualTo(NakReason.BadLength));
    }

    [Test]
    public void UnsolicitedLogDuringPendingReply_GoesToLogHandler_NotToTheReply()
    {
        Harness h = new Harness();
        List<string> logs = new List<string>();
        h.Console.LogReceived = (level, ms, text) => logs.Add(level + "@" + ms + ":" + text);

        ControlRequest req = h.Console.SendCommand("BAUD 38400");
        h.InjectReply(req.Id, 0, false, false, "Baud rate ");
        byte[] log = new byte[5 + 9];
        log[0] = (byte)LogLevel.Warn;
        log[1] = 0x10; log[2] = 0x27; log[3] = 0; log[4] = 0;    // 10000 ms
        Encoding.ASCII.GetBytes("FCS BAD 7").CopyTo(log, 5);
        h.Inject(ControlFrameType.Log, 0, 0, log);
        h.InjectReply(req.Id, 1, true, false, "set to 38400\r\n");

        Assert.That(req.State, Is.EqualTo(ControlRequestState.Completed));
        Assert.That(req.Text, Is.EqualTo("Baud rate set to 38400\r\n"));
        Assert.That(logs, Is.EqualTo(new[] { "Warn@10000:FCS BAD 7" }));
    }

    [Test]
    public void Hello_ParsesIdentity_WithUnknownKeysKept()
    {
        Harness h = new Harness();
        ControlRequest req = h.Console.Hello();
        string text = "name=HDLCGW\nversion=0.2.0\nbuild=Nov  8 2026 12:00:00\nmaxframe=1024\ncaps=cmd,log,stat\ncolour=blue\n";
        byte[] payload = new byte[1 + Encoding.UTF8.GetByteCount(text)];
        payload[0] = 1;
        Encoding.UTF8.GetBytes(text, 0, text.Length, payload, 1);
        h.Inject(ControlFrameType.HelloReply, req.Id, 0x01, payload);

        Assert.That(req.State, Is.EqualTo(ControlRequestState.Completed));
        Assert.That(GatewayIdentity.TryParse(req.Payload, out GatewayIdentity? id), Is.True);
        Assert.That(id!.ProtocolVersion, Is.EqualTo((byte)1));
        Assert.That(id.Name, Is.EqualTo("HDLCGW"));
        Assert.That(id.Version, Is.EqualTo("0.2.0"));
        Assert.That(id.MaxFrame, Is.EqualTo(1024));
        Assert.That(id.Has("log"), Is.True);
        Assert.That(id.Has("wifi"), Is.False);
        Assert.That(id.Values["colour"], Is.EqualTo("blue"));
    }

    [Test]
    public void Hello_ParsesHardwareKeys()
    {
        // The hardware keys HDLCGW and XMSGGW send since 2026-11-23 (board_hello_hardware).
        string text = "name=HDLCGW\nversion=0.3.6\nchip=ESP32-S2\nrev=0.0\nserial=7CDFA1E2B3C4\ncores=1\nmhz=240\n"
                      + "flash=4194304\nflashimage=4194304\nflashmhz=80\nflashmode=qio\n"
                      + "ram=154000\nramfree=12848\nramleast=11044\nramblock=8192\n"
                      + "psram=2097152\npsramfree=2003376\npsramblock=1966068\n"
                      + "pkg=0\nblkver=0.2\nembflash=2\nembpsram=1\nuid=2799C19520D9D46748C31F778D199E61\n"
                      + "flashid=204016\nusbfuse=0000\nvddspi=000\n";
        byte[] payload = new byte[1 + Encoding.UTF8.GetByteCount(text)];
        payload[0] = 1;
        Encoding.UTF8.GetBytes(text, 0, text.Length, payload, 1);

        Assert.That(GatewayIdentity.TryParse(payload, out GatewayIdentity? id), Is.True);
        Assert.That(id!.Revision, Is.EqualTo("0.0"));
        Assert.That(id.Serial, Is.EqualTo("7CDFA1E2B3C4"));
        Assert.That(id.Cores, Is.EqualTo(1));
        Assert.That(id.CpuMhz, Is.EqualTo(240));
        Assert.That(id.FlashBytes, Is.EqualTo(4194304));
        Assert.That(id.FlashImageBytes, Is.EqualTo(4194304));
        Assert.That(id.FlashMhz, Is.EqualTo(80));
        Assert.That(id.FlashMode, Is.EqualTo("qio"));
        Assert.That(id.RamBytes, Is.EqualTo(154000));
        Assert.That(id.RamFree, Is.EqualTo(12848));
        Assert.That(id.RamLeast, Is.EqualTo(11044));
        Assert.That(id.RamBlock, Is.EqualTo(8192));
        Assert.That(id.PsramBytes, Is.EqualTo(2097152));
        Assert.That(id.PsramFree, Is.EqualTo(2003376));
        Assert.That(id.PsramBlock, Is.EqualTo(1966068));
        Assert.That(id.Package, Is.EqualTo("0"));
        Assert.That(id.EfuseBlockVersion, Is.EqualTo("0.2"));
        Assert.That(id.EmbeddedFlash, Is.EqualTo("2"));
        Assert.That(id.EmbeddedPsram, Is.EqualTo("1"));
        Assert.That(id.UniqueId, Is.EqualTo("2799C19520D9D46748C31F778D199E61"));
        Assert.That(id.FlashId, Is.EqualTo("204016"));
        Assert.That(id.UsbFuses, Is.EqualTo("0000"));
        Assert.That(id.VddSpiFuses, Is.EqualTo("000"));
    }

    [Test]
    public void Hello_WithoutHardwareKeys_GivesNullAndEmpty()
    {
        // Firmware from before 2026-11-23, and a value that is not a number.
        string text = "name=HDLCGW\nversion=0.3.5\nmhz=fast\n";
        byte[] payload = new byte[1 + Encoding.UTF8.GetByteCount(text)];
        payload[0] = 1;
        Encoding.UTF8.GetBytes(text, 0, text.Length, payload, 1);

        Assert.That(GatewayIdentity.TryParse(payload, out GatewayIdentity? id), Is.True);
        Assert.That(id!.Revision, Is.Empty);
        Assert.That(id.Serial, Is.Empty);
        Assert.That(id.Cores, Is.Null);
        Assert.That(id.CpuMhz, Is.Null);
        Assert.That(id.FlashBytes, Is.Null);
        Assert.That(id.PsramBytes, Is.Null);
        Assert.That(id.FlashMode, Is.Empty);
    }

    [Test]
    public void Statistics_ParseWith17Fields_AndWith10()
    {
        byte[] full = new byte[17 * 4];
        for (int i = 0; i < 17; i++)
        {
            full[i * 4] = (byte)(i + 1);
        }
        Assert.That(GatewayStatistics.TryParse(full, out GatewayStatistics? s), Is.True);
        Assert.That(s!.FieldCount, Is.EqualTo(17));
        Assert.That(s.SentTotal, Is.EqualTo(1u));
        Assert.That(s.ControlFramesDropped, Is.EqualTo(17u));

        Assert.That(GatewayStatistics.TryParse(new ReadOnlySpan<byte>(full, 0, 40), out GatewayStatistics? old), Is.True);
        Assert.That(old!.FieldCount, Is.EqualTo(10));
        Assert.That(old.LineIdleDropped, Is.EqualTo(10u));
        Assert.That(old.LineFifoOverruns, Is.Null);
        Assert.That(old.ControlFramesDropped, Is.Null);

        Assert.That(GatewayStatistics.TryParse(new byte[7], out _), Is.False);
    }

    [Test]
    public void StatPushAndEvents_ReachTheirHandlers()
    {
        Harness h = new Harness();
        GatewayStatistics? got = null;
        List<string> events = new List<string>();
        h.Console.StatisticsReceived = s => got = s;
        h.Console.EventReceived = (code, text) => events.Add(code + ":" + text);

        h.Console.SetStatisticsPush(1000);
        ControlFrameHeader sent = h.LastSentHeader(out _);
        Assert.That(sent.Type, Is.EqualTo(ControlFrameType.StatPush));

        h.Inject(ControlFrameType.Stat, 0, 0, new byte[8]);
        h.Inject(ControlFrameType.Event, 0, 0, Encoding.ASCII.GetBytes("\u0002FORWARDING"));

        Assert.That(got, Is.Not.Null);
        Assert.That(got!.FieldCount, Is.EqualTo(2));
        Assert.That(events, Is.EqualTo(new[] { "ModeChange:FORWARDING" }));
    }

    [Test]
    public void AReplyThatHasBegun_IsWaitedForLonger()
    {
        // WIFI SCAN: the firmware sends its first line at once and the list seconds later.
        Harness h = new Harness();
        h.Console.BegunMilliseconds = 5000;
        ControlRequest req = h.Console.SendCommand("WIFI SCAN");
        Assert.That(req.Begun, Is.False);
        Assert.That(req.MillisecondsLeft(200), Is.InRange(1, 200), "nothing yet: the caller's time counts");

        h.InjectReply(req.Id, 0, false, false, "Looking for networks (a few seconds)...\r\n");
        Assert.That(req.Begun, Is.True);
        Assert.That(req.MillisecondsLeft(200), Is.InRange(4000, 5000), "begun: the long wait counts");
        Assert.That(req.MillisecondsLeft(60000), Is.InRange(55000, 60000), "a caller that allows more keeps it");

        // The rest comes after the caller's 50 ms are over: still taken.
        Task late = Task.Run(async () =>
        {
            await Task.Delay(300);
            h.InjectReply(req.Id, 1, true, false, "  Net_A\r\n");
        });
        Assert.That(req.Wait(50), Is.EqualTo(ControlRequestState.Completed));
        late.Wait();
        Assert.That(req.Text, Is.EqualTo("Looking for networks (a few seconds)...\r\n  Net_A\r\n"));
        Assert.That(req.MillisecondsLeft(200), Is.EqualTo(0), "ended: nothing left to wait for");
    }

    [Test]
    public async Task AReplyThatBeginsAndNeverEnds_TimesOutAfterTheLongWait()
    {
        Harness h = new Harness();
        h.Console.BegunMilliseconds = 300;
        ControlRequest req = h.Console.SendCommand("WIFI SCAN");
        h.InjectReply(req.Id, 0, false, false, "Looking ...\r\n");
        long start = Environment.TickCount64;
        Assert.That(await req.WaitAsync(50), Is.EqualTo(ControlRequestState.TimedOut));
        Assert.That(Environment.TickCount64 - start, Is.GreaterThanOrEqualTo(200), "not after the caller's 50 ms");
        Assert.That(req.Text, Is.EqualTo("Looking ...\r\n"), "what came is kept");

        // And a reply that never begins ends after the caller's own time.
        ControlRequest silent = h.Console.SendCommand("STAT");
        start = Environment.TickCount64;
        Assert.That(await silent.WaitAsync(50), Is.EqualTo(ControlRequestState.TimedOut));
        Assert.That(Environment.TickCount64 - start, Is.LessThan(250));
        Assert.That(silent.Begun, Is.False);
    }

    [Test]
    public void LateReply_AfterTimeout_IsStray()
    {
        Harness h = new Harness();
        ControlRequest req = h.Console.Ping();
        Assert.That(req.Wait(1), Is.EqualTo(ControlRequestState.TimedOut));
        h.InjectReply(req.Id, 0, true, false, "");
        Assert.That(h.Console.StrayReplies, Is.EqualTo(1));
        Assert.That(req.State, Is.EqualTo(ControlRequestState.TimedOut));
    }

    [Test]
    public void RequestIds_SkipZero_AndWrap()
    {
        Harness h = new Harness();
        ControlRequest first = h.Console.Ping();
        Assert.That(first.Id, Is.EqualTo((byte)1));
        for (int i = 0; i < 254; i++)
        {
            ControlRequest r = h.Console.Ping();
            h.InjectReply(r.Id, 0, true, false, "");
        }
        h.InjectReply(first.Id, 0, true, false, "");
        ControlRequest wrapped = h.Console.Ping();
        Assert.That(wrapped.Id, Is.EqualTo((byte)1));
    }
}
