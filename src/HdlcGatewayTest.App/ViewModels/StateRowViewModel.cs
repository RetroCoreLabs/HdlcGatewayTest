// STATE ROW VIEW MODEL - one label and its value in a pane's State area.
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen

namespace HdlcGatewayTest.App.ViewModels;

/// <summary>
/// One line of a pane's State area: what it is ("Network") and what the board said ("My net").
/// The label never changes; the value is replaced in place at every read, so the row stays where
/// it is on screen.
/// </summary>
public sealed class StateRowViewModel : ObservableObject
{
    private string _value;

    /// <summary>
    /// Create a row.
    /// </summary>
    /// <param name="label">What the value is, in plain words.</param>
    /// <param name="value">The value; "-" stands for none.</param>
    public StateRowViewModel(string label, string value)
    {
        Label = label;
        _value = value;
    }

    /// <summary>What the value is, in plain words.</summary>
    public string Label { get; }

    /// <summary>The value as shown; "-" stands for none.</summary>
    public string Value
    {
        get => _value;
        set => SetProperty(ref _value, value);
    }
}
