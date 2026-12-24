// GATEWAY COMMAND RESULT - what a console command answered, and whether it was carried out.
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen

namespace HdlcGatewayTest.Gateway;

/// <summary>What became of one console command sent to a gateway.</summary>
public enum GatewayCommandOutcome
{
    /// <summary>
    /// The firmware carried it out: the reply came whole without the ERROR flag, from a firmware
    /// that sets that flag on every refusal (HDLCGW and XMSGGW from 0.4.0, "state" in its caps).
    /// </summary>
    Done,

    /// <summary>
    /// The firmware says it was NOT carried out: the reply came whole with the ERROR flag, or
    /// the frame itself was refused (NAK). The text says why.
    /// </summary>
    Refused,

    /// <summary>
    /// A reply came, but it does not say which: an older firmware or the text console (neither
    /// marks a refused argument), or a reply chunk was lost on the way. Read the text.
    /// </summary>
    Unknown,

    /// <summary>Nothing came back in time.</summary>
    NoAnswer,

    /// <summary>The command was never sent: not connected, or the endpoint carries frames only.</summary>
    NotSent,
}

/// <summary>The reply text of a console command and what became of the command.</summary>
/// <param name="Text">The reply, or a notice when there was none.</param>
/// <param name="Outcome">What became of the command.</param>
public readonly record struct GatewayCommandResult(string Text, GatewayCommandOutcome Outcome);
