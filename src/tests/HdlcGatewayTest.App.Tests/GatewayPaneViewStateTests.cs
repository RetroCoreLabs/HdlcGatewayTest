// GATEWAY PANE VIEW STATE TESTS - the State area as the real pane view draws it, off screen.
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen

using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using HdlcGatewayTest.App.Services;
using HdlcGatewayTest.App.ViewModels;
using HdlcGatewayTest.App.Views;
using HdlcGatewayTest.Gateway;
using NUnit.Framework;

namespace HdlcGatewayTest.App.Tests;

/// <summary>
/// The view model tests say what the State area holds; these say the pane view really draws it.
/// The real view in a window that Avalonia.Headless draws off screen, with the real application
/// (so the real theme), against a fake gateway. Nothing opens on the desktop and no picture is
/// written.
/// </summary>
[TestFixture]
public sealed class GatewayPaneViewStateTests
{
    private HeadlessUnitTestSession? _session;

    [OneTimeSetUp]
    public void Start()
    {
        // The same application setup as the screenshot test: Screenshots.BuildAvaloniaApp.
        _session = HeadlessUnitTestSession.StartNew(typeof(Screenshots));
    }

    [OneTimeTearDown]
    public void Stop()
    {
        _session?.Dispose();
    }

    [Test]
    public void StateArea_ShowsTheReasonWhenEmpty_ThenTheRowsInColumns()
    {
        _session!.Dispatch(DrawAndCheck, CancellationToken.None).GetAwaiter().GetResult();
    }

    private static void DrawAndCheck()
    {
        using GatewaySessionSet set = new GatewaySessionSet();
        set.Start();
        FakeFactory factory = new FakeFactory();
        GatewayPaneViewModel vm = new GatewayPaneViewModel(set, set.A, factory, new AvaloniaUiDispatcher(), 1362)
        {
            BoardStateRefreshPeriod = TimeSpan.FromHours(1),    // one read at connect is all this test needs
        };
        GatewayPaneView view = new GatewayPaneView { DataContext = vm };
        // 448 wide: the pane of the smallest main window (900 wide, two panes and a splitter).
        Window window = new Window { Content = view, Width = 448, Height = 600 };
        window.Show();
        try
        {
            Screenshots.PumpFor(100);
            ItemsControl list = view.FindControl<ItemsControl>("BoardStateList")!;
            TextBlock note = view.FindControl<TextBlock>("BoardStateNoteText")!;
            Assert.That(list, Is.Not.Null);
            Assert.That(note, Is.Not.Null);

            // Nothing connected: one line that says so, and no rows taking up room.
            Assert.That(note.Text, Is.EqualTo(GatewayPaneViewModel.StateNoteNotConnected));
            Assert.That(note.Bounds.Width, Is.GreaterThan(0), "the note is drawn");
            Assert.That(list.IsVisible, Is.False);

            vm.Endpoints.Add("NEW");
            vm.SelectedEndpoint = "NEW";
            vm.ConnectCommand.Execute(null);
            Assert.That(Screenshots.PumpUntil(() => vm.HasBoardState), Is.True, "state read after the connect");
            Screenshots.PumpFor(200);

            Assert.That(note.Text, Does.StartWith("Read at "));
            Assert.That(list.IsVisible, Is.True);
            Assert.That(list.ItemCount, Is.EqualTo(16));
            double firstTop = 0;
            double secondTop = 0;
            for (int i = 0; i < list.ItemCount; i++)
            {
                ContentPresenter? item = list.ContainerFromIndex(i) as ContentPresenter;
                Assert.That(item, Is.Not.Null, "row " + i + " has a container");
                Grid? pair = item!.Child as Grid;
                Assert.That(pair, Is.Not.Null, "row " + i + " is a label and value pair");
                TextBlock label = (TextBlock)pair!.Children[0];
                TextBlock value = (TextBlock)pair.Children[1];
                Assert.That(label.Text, Is.EqualTo(vm.BoardStateRows[i].Label));
                Assert.That(value.Text, Is.EqualTo(vm.BoardStateRows[i].Value));
                Assert.That(label.Bounds.Width, Is.GreaterThan(0), label.Text + " is drawn");
                Assert.That(value.Bounds.Width, Is.GreaterThan(0), label.Text + " has a drawn value");
                Assert.That(item.Bounds.Right, Is.LessThanOrEqualTo(list.Bounds.Width), label.Text + " is not cut off at the right");
                if (i == 0)
                {
                    firstTop = item.Bounds.Top;
                }
                if (i == 1)
                {
                    secondTop = item.Bounds.Top;
                }
            }
            Assert.That(secondTop, Is.EqualTo(firstTop), "two columns fit in the narrowest pane");

            // A wider pane takes more columns, so the area gets lower.
            double narrowHeight = list.Bounds.Height;
            window.Width = 760;
            Screenshots.PumpFor(200);
            Assert.That(list.Bounds.Height, Is.LessThan(narrowHeight));

            // Disconnected again: the rows go, the reason comes back.
            vm.DisconnectCommand.Execute(null);
            Assert.That(Screenshots.PumpUntil(() => !vm.IsConnected && !vm.HasBoardState), Is.True);
            Screenshots.PumpFor(100);
            Assert.That(list.IsVisible, Is.False);
            Assert.That(note.Text, Is.EqualTo(GatewayPaneViewModel.StateNoteNotConnected));
        }
        finally
        {
            window.Close();
            vm.Dispose();
        }
        Assert.That(Screenshots.PumpUntil(() => !vm.IsBoardStatePolling, 2000), Is.True, "no state loop is left running");
    }
}
