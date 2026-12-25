// GATEWAY PANE STATE TESTS - the State area of a pane: when the board is asked, what is shown, when it stops.
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen

using System.Collections.Concurrent;
using System.Text;
using HdlcGatewayTest.App.Services;
using HdlcGatewayTest.App.ViewModels;
using HdlcGatewayTest.Core;
using HdlcGatewayTest.Core.Tests;
using HdlcGatewayTest.Gateway;
using NUnit.Framework;

namespace HdlcGatewayTest.App.Tests;

/// <summary>
/// A UI thread for tests: posted work waits in a queue until the test thread runs it, so the view
/// model is touched by one thread only, as in the real window.
/// </summary>
public sealed class QueuedDispatcher : IUiDispatcher
{
    private readonly ConcurrentQueue<Action> _queue = new ConcurrentQueue<Action>();

    /// <inheritdoc/>
    public void Post(Action action)
    {
        _queue.Enqueue(action);
    }

    /// <summary>Run everything posted so far, on the calling thread.</summary>
    public void RunJobs()
    {
        while (_queue.TryDequeue(out Action? action))
        {
            action();
        }
    }
}

[TestFixture]
public sealed class GatewayPaneStateTests
{
    /// <summary>A time between two reads so long that only the first read and Refresh ever ask.</summary>
    private static readonly TimeSpan Never = TimeSpan.FromHours(1);

    /// <summary>A time between two reads short enough to see several within a test.</summary>
    private static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(30);

    private GatewaySessionSet _set = null!;
    private FakeFactory _factory = null!;
    private QueuedDispatcher _ui = null!;
    private GatewayPaneViewModel _vm = null!;

    [SetUp]
    public void SetUp()
    {
        _set = new GatewaySessionSet();
        _set.Start();
        _factory = new FakeFactory();
        _ui = new QueuedDispatcher();
        _vm = new GatewayPaneViewModel(_set, _set.A, _factory, _ui, 1362);
    }

    [TearDown]
    public void TearDown()
    {
        _vm.Dispose();
        _set.Dispose();
        Assert.That(WaitUntil(() => !_vm.IsBoardStatePolling), Is.True, "no state loop is left running after a test");
    }

    /// <summary>Run the posted UI work until the condition holds or the time is up.</summary>
    private bool WaitUntil(Func<bool> condition, int milliseconds = 5000)
    {
        long deadline = Environment.TickCount64 + milliseconds;
        while (Environment.TickCount64 < deadline)
        {
            _ui.RunJobs();
            if (condition())
            {
                return true;
            }
            Thread.Sleep(5);
        }
        _ui.RunJobs();
        return condition();
    }

    /// <summary>Let time pass while the posted UI work keeps running.</summary>
    private void Settle(int milliseconds)
    {
        long end = Environment.TickCount64 + milliseconds;
        while (Environment.TickCount64 < end)
        {
            _ui.RunJobs();
            Thread.Sleep(5);
        }
        _ui.RunJobs();
    }

    private void Connect(string endpoint, bool textConsole = false)
    {
        if (!_vm.Endpoints.Contains(endpoint))
        {
            _vm.Endpoints.Add(endpoint);    // NEW and TCP are not in the factory's list
        }
        _vm.SelectedEndpoint = endpoint;
        _vm.UseTextConsole = textConsole;
        _vm.ConnectCommand.Execute(null);
        Assert.That(WaitUntil(() => _vm.IsConnected && _vm.StateText != "connecting..." && _vm.StateText != "probing...", 8000),
                    Is.True, "connected to " + endpoint);
    }

    /// <summary>The value shown beside a label, or null when the State area has no such row.</summary>
    private string? Row(string label)
    {
        for (int i = 0; i < _vm.BoardStateRows.Count; i++)
        {
            if (_vm.BoardStateRows[i].Label == label)
            {
                return _vm.BoardStateRows[i].Value;
            }
        }
        return null;
    }

    private static int CountStateFrames(FakeGateway gw)
    {
        int n = 0;
        for (int i = 0; i < gw.ControlFrames.Count; i++)
        {
            if (gw.ControlFrames[i].Type == ControlFrameType.State)
            {
                n++;
            }
        }
        return n;
    }

    private bool HasNotice(string contains)
    {
        for (int i = 0; i < _vm.ConsoleLines.Count; i++)
        {
            ConsoleLine l = _vm.ConsoleLines[i].Line;
            if (l.Kind == ConsoleLineKind.Notice && l.Text.Contains(contains, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    [Test]
    public void NotConnected_SaysSo_AndRefreshIsOff()
    {
        Assert.That(_vm.BoardStateNote, Is.EqualTo(GatewayPaneViewModel.StateNoteNotConnected));
        Assert.That(_vm.HasBoardState, Is.False);
        Assert.That(_vm.RefreshBoardStateCommand.CanExecute(null), Is.False);
        Assert.That(_vm.IsBoardStatePolling, Is.False);
    }

    [Test]
    public void Connect_ToAFirmwareThatAnswersState_FillsTheRows_RightAway()
    {
        _vm.BoardStateRefreshPeriod = Never;

        Connect("NEW");

        Assert.That(WaitUntil(() => _vm.HasBoardState), Is.True, "read once right after the connect, without Refresh");
        Assert.That(Row("WiFi"), Is.EqualTo("on"));
        Assert.That(Row("Network"), Is.EqualTo("My net=5G"));
        Assert.That(Row("WiFi state"), Is.EqualTo("connected"));
        Assert.That(Row("Address"), Is.EqualTo("192.168.1.94"));
        Assert.That(Row("Signal"), Is.EqualTo("-72 dBm"));
        Assert.That(Row("Host name"), Is.EqualTo("hdlcgw"));
        Assert.That(Row("Line rate"), Is.EqualTo("307200 bit/s"));
        Assert.That(Row("Firmware log"), Is.EqualTo("2 (warn)"));
        // FakeGateway.HdlcgwState has the "tcp" keys, so the TCP link is shown.
        Assert.That(Row("TCP link"), Is.EqualTo("client"));
        Assert.That(Row("TCP host/port"), Is.EqualTo("192.168.1.180:10362"));
        Assert.That(Row("Listening"), Is.EqualTo("no"));
        Assert.That(Row("Connected"), Is.EqualTo("yes"));
        Assert.That(Row("TCP peer"), Is.EqualTo("192.168.1.180"));
        Assert.That(Row("Mirror"), Is.EqualTo("off"));
        Assert.That(Row("Wireless"), Is.EqualTo("on"));
        // ... and no "node" key, so the node rows are not.
        Assert.That(Row("Node"), Is.Null);
        Assert.That(_vm.BoardStateRows.Count, Is.EqualTo(16));
        Assert.That(_vm.BoardStateNote, Does.Match(@"^Read at \d\d:\d\d:\d\d\.$"));
        Assert.That(_vm.RefreshBoardStateCommand.CanExecute(null), Is.True);
        Assert.That(_factory.Gateways["NEW"].StateRequests, Is.EqualTo(1));
    }

    [Test]
    public void OlderFirmware_SaysWhyThereIsNothing_AndIsNeverAsked()
    {
        _vm.BoardStateRefreshPeriod = Fast;

        Connect("GOOD");    // caps=cmd,log,stat: no "state"
        Settle(300);        // ten times the time between two reads

        Assert.That(_vm.BoardStateNote, Is.EqualTo(GatewayPaneViewModel.StateNoteOldFirmware));
        Assert.That(_vm.HasBoardState, Is.False);
        Assert.That(_vm.RefreshBoardStateCommand.CanExecute(null), Is.False);
        Assert.That(_vm.IsBoardStatePolling, Is.False);
        // Even Refresh pressed through code sends nothing.
        _vm.RefreshBoardStateCommand.Execute(null);
        _vm.ReadBoardStateNowAsync().GetAwaiter().GetResult();
        Settle(50);
        Assert.That(CountStateFrames(_factory.Gateways["GOOD"]), Is.EqualTo(0), "no STATE frame was sent");
        Assert.That(HasNotice("STATE"), Is.False, "and the session was not even asked");
    }

    [Test]
    public void TextConsole_SaysWhyThereIsNothing_AndIsNeverAsked()
    {
        _vm.BoardStateRefreshPeriod = Fast;

        Connect("OLD", textConsole: true);
        Settle(200);

        Assert.That(_vm.StateText, Is.EqualTo("TEXT CONSOLE (legacy)"));
        Assert.That(_vm.BoardStateNote, Is.EqualTo(GatewayPaneViewModel.StateNoteTextConsole));
        Assert.That(_vm.HasBoardState, Is.False);
        Assert.That(_vm.IsBoardStatePolling, Is.False);
        Assert.That(HasNotice("STATE"), Is.False, "the session was not asked");
    }

    [Test]
    public void FramesOnlyEndpoint_SaysWhyThereIsNothing_AndIsNeverAsked()
    {
        _vm.BoardStateRefreshPeriod = Fast;

        Connect("TCP");
        Settle(200);

        Assert.That(_vm.StateText, Is.EqualTo("FRAMES ONLY (TCP)"));
        Assert.That(_vm.BoardStateNote, Is.EqualTo(GatewayPaneViewModel.StateNoteFramesOnly));
        Assert.That(_vm.HasBoardState, Is.False);
        Assert.That(_vm.IsBoardStatePolling, Is.False);
        Assert.That(_factory.Gateways["TCP"].ControlFrames.Count, Is.EqualTo(0), "no control frame at all on this endpoint");
    }

    [Test]
    public void Refresh_ReadsAgain_AndShowsTheNewValue()
    {
        _vm.BoardStateRefreshPeriod = Never;
        Connect("NEW");
        Assert.That(WaitUntil(() => Row("Line rate") == "307200 bit/s"), Is.True);
        FakeGateway gw = _factory.Gateways["NEW"];
        gw.StateText = FakeGateway.HdlcgwState.Replace("baud=307200", "baud=9600");
        Settle(100);
        Assert.That(Row("Line rate"), Is.EqualTo("307200 bit/s"), "nothing reads by itself with this long a wait");
        StateRowViewModel rowBefore = _vm.BoardStateRows[6];

        _vm.RefreshBoardStateCommand.Execute(null);

        Assert.That(WaitUntil(() => Row("Line rate") == "9600 bit/s"), Is.True);
        Assert.That(gw.StateRequests, Is.EqualTo(2));
        Assert.That(_vm.BoardStateRows[6], Is.SameAs(rowBefore), "the value is replaced in place, the row stays");
    }

    [Test]
    public void Timer_ReadsAgainByItself()
    {
        _vm.BoardStateRefreshPeriod = Fast;
        Connect("NEW");
        Assert.That(WaitUntil(() => Row("Signal") == "-72 dBm"), Is.True);
        FakeGateway gw = _factory.Gateways["NEW"];

        gw.StateText = FakeGateway.HdlcgwState.Replace("rssi=-72", "rssi=-55");

        Assert.That(WaitUntil(() => Row("Signal") == "-55 dBm"), Is.True, "shown without Refresh");
        Assert.That(gw.StateRequests, Is.GreaterThan(1));
    }

    [Test]
    public void TimerReads_AreNotInTheFrameListOrTheConsole_RefreshIs()
    {
        _vm.BoardStateRefreshPeriod = Fast;
        Connect("NEW");
        Assert.That(WaitUntil(() => _vm.HasBoardState), Is.True);
        FakeGateway gw = _factory.Gateways["NEW"];
        int frames = _set.A.Frames.Since(0).Count;
        int lines = _set.A.Console.Since(0).Count;
        int requests = gw.StateRequests;

        // Many reads by the timer: the frame list is for the line's frames and stays as it was.
        Assert.That(WaitUntil(() => gw.StateRequests >= requests + 5), Is.True);
        Assert.That(_set.A.Frames.Since(0).Count, Is.EqualTo(frames));
        Assert.That(_set.A.Console.Since(0).Count, Is.EqualTo(lines));
        Assert.That(_set.A.StateFramesNotListed, Is.GreaterThanOrEqualTo(10), "counted instead");

        // The board stops answering: the State area says so, the console is not filled with it.
        gw.StateText = null;
        Assert.That(WaitUntil(() => _vm.BoardStateNote.StartsWith("The board did not answer", StringComparison.Ordinal)), Is.True);
        requests = gw.StateRequests;
        Assert.That(WaitUntil(() => gw.StateRequests >= requests + 3), Is.True);
        Assert.That(_set.A.Console.Since(0).Count, Is.EqualTo(lines));
        Assert.That(_set.A.Frames.Since(0).Count, Is.EqualTo(frames));
    }

    [Test]
    public void Refresh_IsListedInTheFrameList()
    {
        _vm.BoardStateRefreshPeriod = Never;
        Connect("NEW");
        Assert.That(WaitUntil(() => _vm.HasBoardState), Is.True);
        Settle(50);
        int frames = _set.A.Frames.Since(0).Count;

        _vm.ReadBoardStateNowAsync().GetAwaiter().GetResult();

        Assert.That(_set.A.Frames.Since(0).Count, Is.EqualTo(frames + 2), "the person asked: STATE and its answer are shown");
    }

    [Test]
    public void AReadByAnyoneElse_ShowsInThePaneToo()
    {
        _vm.BoardStateRefreshPeriod = Never;
        Connect("NEW");
        Assert.That(WaitUntil(() => _vm.HasBoardState), Is.True);
        _factory.Gateways["NEW"].StateText = FakeGateway.HdlcgwState.Replace("hostname=hdlcgw", "hostname=bench2");

        // What the MCP tool hdlc_state does: it asks the session, not the pane.
        GatewayState? state = _set.A.ReadStateAsync(FrameSource.Mcp).GetAwaiter().GetResult();

        Assert.That(state, Is.Not.Null);
        Assert.That(WaitUntil(() => Row("Host name") == "bench2"), Is.True);
    }

    [Test]
    public void AFailedRead_KeepsTheOldValues_AndSaysWhenTheyAreFrom()
    {
        _vm.BoardStateRefreshPeriod = Never;
        Connect("NEW");
        Assert.That(WaitUntil(() => _vm.HasBoardState), Is.True);
        FakeGateway gw = _factory.Gateways["NEW"];

        gw.StateText = null;    // the firmware now answers NAK
        _vm.RefreshBoardStateCommand.Execute(null);

        Assert.That(WaitUntil(() => _vm.BoardStateNote.StartsWith("The board did not answer the latest read.", StringComparison.Ordinal)),
                    Is.True, _vm.BoardStateNote);
        Assert.That(_vm.BoardStateNote, Does.Match(@"Last read at \d\d:\d\d:\d\d\.$"));
        Assert.That(_vm.BoardStateRows.Count, Is.EqualTo(16), "the rows are still there");
        Assert.That(Row("Network"), Is.EqualTo("My net=5G"));
        Assert.That(Row("Address"), Is.EqualTo("192.168.1.94"));

        // The next good answer clears the remark.
        gw.StateText = FakeGateway.HdlcgwState.Replace("ip=192.168.1.94", "ip=192.168.1.95");
        _vm.RefreshBoardStateCommand.Execute(null);
        Assert.That(WaitUntil(() => Row("Address") == "192.168.1.95"), Is.True);
        Assert.That(_vm.BoardStateNote, Does.StartWith("Read at "));
    }

    [Test]
    public void Disconnect_StopsTheTimer_AndEmptiesTheArea()
    {
        _vm.BoardStateRefreshPeriod = Never;    // the loop is inside its long wait when the pane disconnects
        Connect("NEW");
        Assert.That(WaitUntil(() => _vm.HasBoardState), Is.True);
        Assert.That(_vm.IsBoardStatePolling, Is.True);
        FakeGateway gw = _factory.Gateways["NEW"];
        int asked = gw.StateRequests;

        _vm.DisconnectCommand.Execute(null);

        Assert.That(WaitUntil(() => !_vm.IsConnected), Is.True);
        Assert.That(WaitUntil(() => !_vm.IsBoardStatePolling, 2000), Is.True, "the loop ends with the connection, not an hour later");
        Assert.That(_vm.HasBoardState, Is.False);
        Assert.That(_vm.BoardStateRows.Count, Is.EqualTo(0));
        Assert.That(_vm.BoardStateNote, Is.EqualTo(GatewayPaneViewModel.StateNoteNotConnected));
        Assert.That(_vm.RefreshBoardStateCommand.CanExecute(null), Is.False);
        Settle(200);
        Assert.That(gw.StateRequests, Is.EqualTo(asked), "no STATE frame after the disconnect");
    }

    [Test]
    public void Disconnect_WithAFastTimer_NoFurtherStateFramesArrive()
    {
        _vm.BoardStateRefreshPeriod = Fast;
        Connect("NEW");
        FakeGateway gw = _factory.Gateways["NEW"];
        Assert.That(WaitUntil(() => gw.StateRequests >= 3), Is.True, "the timer is running");

        _vm.DisconnectCommand.Execute(null);

        Assert.That(WaitUntil(() => !_vm.IsConnected), Is.True);
        Assert.That(WaitUntil(() => !_vm.IsBoardStatePolling, 2000), Is.True);
        int asked = gw.StateRequests;
        Settle(300);
        Assert.That(gw.StateRequests, Is.EqualTo(asked));
        Assert.That(_vm.HasBoardState, Is.False, "a late answer does not fill a disconnected pane");
    }

    [Test]
    public void Reconnect_StartsOneNewTimer_ForTheNewConnection()
    {
        _vm.BoardStateRefreshPeriod = Never;
        Connect("NEW");
        Assert.That(WaitUntil(() => _vm.HasBoardState), Is.True);
        FakeGateway first = _factory.Gateways["NEW"];
        _vm.DisconnectCommand.Execute(null);
        Assert.That(WaitUntil(() => !_vm.IsConnected && !_vm.IsBoardStatePolling), Is.True);

        _vm.ConnectCommand.Execute(null);

        Assert.That(WaitUntil(() => _vm.HasBoardState), Is.True, "read again right after the new connect");
        FakeGateway second = _factory.Gateways["NEW"];
        Assert.That(second, Is.Not.SameAs(first));
        Settle(100);
        Assert.That(second.StateRequests, Is.EqualTo(1), "one loop, one first read");
        Assert.That(first.StateRequests, Is.EqualTo(1));
    }

    [Test]
    public void Reconnect_SeenOnlyWhenItIsDone_ReadsTheNewBoard()
    {
        _vm.BoardStateRefreshPeriod = Never;
        Connect("NEW");
        Assert.That(WaitUntil(() => Row("Host name") == "hdlcgw"), Is.True);
        FakeGateway first = _factory.Gateways["NEW"];

        // Somebody else (an MCP client calling hdlc_open) connects the pane's session again. The
        // UI thread is busy meanwhile: it sees neither the disconnect nor the steps in between,
        // only the finished new connection.
        IGatewayTransport transport = _factory.Create("NEW");
        FakeGateway second = _factory.Gateways["NEW"];
        second.StateText = FakeGateway.HdlcgwState.Replace("hostname=hdlcgw", "hostname=second");
        _set.A.Connect(transport);

        Assert.That(WaitUntil(() => Row("Host name") == "second"), Is.True, "the new board is read without Refresh");
        Assert.That(second.StateRequests, Is.EqualTo(1));
        Assert.That(first.StateRequests, Is.EqualTo(1));
        Assert.That(_vm.IsBoardStatePolling, Is.True);
    }

    [Test]
    public void AnAnswerStillWaitingForTheUiThread_WhenThePaneStops_IsNotShown()
    {
        _vm.BoardStateRefreshPeriod = Never;
        Connect("NEW");
        Assert.That(WaitUntil(() => Row("Host name") == "hdlcgw"), Is.True);
        _factory.Gateways["NEW"].StateText = FakeGateway.HdlcgwState.Replace("hostname=hdlcgw", "hostname=late");

        // The answer is read, and its "show this" waits in the UI thread's queue (nothing runs
        // the queue here) while the pane stops.
        Assert.That(_set.A.ReadStateAsync(FrameSource.Mcp).GetAwaiter().GetResult(), Is.Not.Null);
        _vm.Dispose();
        Settle(100);

        Assert.That(Row("Host name"), Is.EqualTo("hdlcgw"), "an answer that comes after the stop changes nothing");
    }

    [Test]
    public void Dispose_StopsTheTimer_WhileStillConnected()
    {
        _vm.BoardStateRefreshPeriod = Fast;
        Connect("NEW");
        FakeGateway gw = _factory.Gateways["NEW"];
        Assert.That(WaitUntil(() => gw.StateRequests >= 3), Is.True, "the timer is running");

        _vm.Dispose();

        Assert.That(WaitUntil(() => !_vm.IsBoardStatePolling, 2000), Is.True);
        int asked = gw.StateRequests;
        Settle(300);
        Assert.That(_set.A.Link, Is.Not.Null, "the session is still connected: only the pane stopped asking");
        Assert.That(gw.StateRequests, Is.EqualTo(asked), "no STATE frame after Dispose");
        Assert.That(_vm.RefreshBoardStateCommand.CanExecute(null), Is.False);

        // And it no longer follows the session: a read by someone else is not shown.
        gw.StateText = FakeGateway.HdlcgwState.Replace("hostname=hdlcgw", "hostname=other");
        Assert.That(_set.A.ReadStateAsync(FrameSource.Mcp).GetAwaiter().GetResult(), Is.Not.Null);
        Settle(100);
        Assert.That(Row("Host name"), Is.EqualTo("hdlcgw"));
    }

    [Test]
    public void TrafficTest_NoStateFrameWhileItRuns_ThenTheTimerCarriesOn()
    {
        _vm.BoardStateRefreshPeriod = Fast;
        Connect("NEW");
        Assert.That(WaitUntil(() => _vm.HasBoardState), Is.True);
        FakeGateway gw = _factory.Gateways["NEW"];
        TrafficTestSettings settings = new TrafficTestSettings
        {
            Rates = new uint[] { 38400 },
            SecondsPerRate = 2,
            FrameLength = 32,
            WindowBytes = 300,
            TimeoutSeconds = 1,
            Path = TrafficTestPath.LoopbackA,
        };

        Task<bool> run = _set.RunTrafficTestAsync(settings, new TrafficTestRecorder());
        Assert.That(_set.A.InTrafficTest, Is.True);
        // A read sent in the very moment the test started is allowed to finish; from then on none.
        Settle(150);
        int askedAtStart = gw.StateRequests;
        Assert.That(WaitUntil(() => _vm.BoardStateNote.StartsWith("Not read while the traffic test runs.", StringComparison.Ordinal), 1000),
                    Is.True, _vm.BoardStateNote);
        Settle(600);    // twenty times the time between two reads
        bool stillRunning = _set.A.InTrafficTest;
        int askedDuring = gw.StateRequests;

        Assert.That(stillRunning, Is.True, "the test must still run when the count is taken");
        Assert.That(askedDuring, Is.EqualTo(askedAtStart), "no STATE frame while the traffic test runs");
        Assert.That(_vm.BoardStateRows.Count, Is.EqualTo(16), "the values from before the test stay");
        Assert.That(_vm.BoardStateNote, Does.Match(@"Last read at \d\d:\d\d:\d\d\.$"));
        Assert.That(HasNotice("STATE is not read"), Is.False, "the pane did not even ask the session");

        run.GetAwaiter().GetResult();
        Assert.That(WaitUntil(() => gw.StateRequests > askedDuring), Is.True, "reads carry on after the test");
        Assert.That(WaitUntil(() => _vm.BoardStateNote.StartsWith("Read at ", StringComparison.Ordinal)), Is.True, _vm.BoardStateNote);
    }

    [Test]
    public void RefreshPeriod_IsFiveSecondsUnlessSet_AndMustBeMoreThanZero()
    {
        Assert.That(_vm.BoardStateRefreshPeriod, Is.EqualTo(TimeSpan.FromSeconds(5)));
        Assert.That(() => _vm.BoardStateRefreshPeriod = TimeSpan.Zero, Throws.TypeOf<ArgumentOutOfRangeException>());
    }

    private static GatewayState Parse(string text)
    {
        Assert.That(GatewayState.TryParse(Encoding.UTF8.GetBytes(text), out GatewayState? state), Is.True);
        return state!;
    }

    private static string? Value(List<StateRowViewModel> rows, string label)
    {
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i].Label == label)
            {
                return rows[i].Value;
            }
        }
        return null;
    }

    [Test]
    public void Rows_EmptyValuesShowAsADash()
    {
        List<StateRowViewModel> rows = GatewayPaneViewModel.BuildBoardStateRows(Parse(
            "wifi=off\nssid=\nwifi_state=no_ssid\nip=\nrssi=0\nhostname=\nbaud=0\nlog=0\n"));

        Assert.That(rows.Count, Is.EqualTo(8), "the common rows only: no tcp key, no node key");
        Assert.That(Value(rows, "WiFi"), Is.EqualTo("off"));
        Assert.That(Value(rows, "Network"), Is.EqualTo("-"));
        Assert.That(Value(rows, "WiFi state"), Is.EqualTo("no ssid"));
        Assert.That(Value(rows, "Address"), Is.EqualTo("-"));
        Assert.That(Value(rows, "Signal"), Is.EqualTo("-"));
        Assert.That(Value(rows, "Host name"), Is.EqualTo("-"));
        Assert.That(Value(rows, "Line rate"), Is.EqualTo("-"));
        Assert.That(Value(rows, "Firmware log"), Is.EqualTo("0 (off)"));
    }

    [Test]
    public void Rows_TcpLink_OnlyWhenTheFirmwareSentIt_ServerAndOff()
    {
        List<StateRowViewModel> server = GatewayPaneViewModel.BuildBoardStateRows(Parse(
            "wifi=on\ntcp=server\ntcp_port=1362\ntcp_host=\ntcp_listening=yes\ntcp_connected=no\ntcp_peer=\nmirror=on\nwireless=off\n"));
        Assert.That(Value(server, "TCP link"), Is.EqualTo("server"));
        Assert.That(Value(server, "TCP host/port"), Is.EqualTo("port 1362"));
        Assert.That(Value(server, "Listening"), Is.EqualTo("yes"));
        Assert.That(Value(server, "Connected"), Is.EqualTo("no"));
        Assert.That(Value(server, "TCP peer"), Is.EqualTo("-"));
        Assert.That(Value(server, "Mirror"), Is.EqualTo("on"));
        Assert.That(Value(server, "Wireless"), Is.EqualTo("off"));

        List<StateRowViewModel> off = GatewayPaneViewModel.BuildBoardStateRows(Parse("wifi=on\ntcp=off\ntcp_port=0\n"));
        Assert.That(Value(off, "TCP link"), Is.EqualTo("off"));
        Assert.That(Value(off, "TCP host/port"), Is.EqualTo("-"));

        List<StateRowViewModel> none = GatewayPaneViewModel.BuildBoardStateRows(Parse("wifi=on\n"));
        Assert.That(Value(none, "TCP link"), Is.Null);
        Assert.That(Value(none, "Firmware log"), Is.EqualTo("-"), "no log key at all");
    }

    [Test]
    public void Rows_Node_OnlyWhenTheFirmwareSentIt()
    {
        List<StateRowViewModel> rows = GatewayPaneViewModel.BuildBoardStateRows(Parse(
            "wifi=on\nssid=lab\nwifi_state=connected\nip=10.0.0.7\nrssi=-60\nhostname=xmsggw\nbaud=38400\nlog=3\n"
            + "node=5\nlink=up\npeer=7\nusers=2\n"));

        Assert.That(rows.Count, Is.EqualTo(12));
        Assert.That(Value(rows, "Node"), Is.EqualTo("5"));
        Assert.That(Value(rows, "Link"), Is.EqualTo("up"));
        Assert.That(Value(rows, "Peer node"), Is.EqualTo("7"));
        Assert.That(Value(rows, "Users"), Is.EqualTo("2"));
        Assert.That(Value(rows, "TCP link"), Is.Null);
        Assert.That(Value(rows, "Firmware log"), Is.EqualTo("3 (info)"));

        List<StateRowViewModel> unset = GatewayPaneViewModel.BuildBoardStateRows(Parse("wifi=on\nnode=0\nlink=down\nusers=0\n"));
        Assert.That(Value(unset, "Node"), Is.EqualTo("-"));
        Assert.That(Value(unset, "Link"), Is.EqualTo("down"));
        Assert.That(Value(unset, "Peer node"), Is.EqualTo("-"), "not known yet");
        Assert.That(Value(unset, "Users"), Is.EqualTo("0"));
        Assert.That(Value(unset, "WiFi reason"), Is.Null, "XMSGGW 0.4.0 did not send the key: no row");
    }

    [Test]
    public void Rows_WifiReason_OnlyWhenTheFirmwareSentIt_NumberAndNameWhereKnown()
    {
        const string head = "wifi=on\nssid=lab\nwifi_state=no_ssid\nip=\nrssi=0\nhostname=xmsggw\nbaud=38400\nlog=3\n";

        List<StateRowViewModel> rows = GatewayPaneViewModel.BuildBoardStateRows(Parse(head + "wifi_reason=201\nnode=5\nlink=up\npeer=7\nusers=2\n"));
        Assert.That(rows.Count, Is.EqualTo(13));
        Assert.That(rows[8].Label, Is.EqualTo("WiFi reason"), "after the eight shared rows, before the firmware's own");
        Assert.That(rows[8].Value, Is.EqualTo("201 (network not found)"));

        Assert.That(Value(GatewayPaneViewModel.BuildBoardStateRows(Parse(head + "wifi_reason=0\n")), "WiFi reason"), Is.EqualTo("-"), "never lost");
        Assert.That(Value(GatewayPaneViewModel.BuildBoardStateRows(Parse(head + "wifi_reason=8\n")), "WiFi reason"), Is.EqualTo("8 (the board left the network)"));
        Assert.That(Value(GatewayPaneViewModel.BuildBoardStateRows(Parse(head + "wifi_reason=15\n")), "WiFi reason"), Is.EqualTo("15 (4-way handshake timeout)"));
        Assert.That(Value(GatewayPaneViewModel.BuildBoardStateRows(Parse(head + "wifi_reason=202\n")), "WiFi reason"), Is.EqualTo("202 (authentication failed)"));
        Assert.That(Value(GatewayPaneViewModel.BuildBoardStateRows(Parse(head + "wifi_reason=204\n")), "WiFi reason"), Is.EqualTo("204 (handshake timeout)"));
        Assert.That(Value(GatewayPaneViewModel.BuildBoardStateRows(Parse(head + "wifi_reason=77\n")), "WiFi reason"), Is.EqualTo("77"), "a number this program has no name for");
        Assert.That(Value(GatewayPaneViewModel.BuildBoardStateRows(Parse(head)), "WiFi reason"), Is.Null);
    }
}
