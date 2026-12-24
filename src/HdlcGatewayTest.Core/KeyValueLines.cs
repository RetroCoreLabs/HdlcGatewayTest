// KEY VALUE LINES - the "key=value" text of a HELLO_REPLY and a STATE_REPLY, read into a table.
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen

namespace HdlcGatewayTest.Core;

/// <summary>
/// Reads the text both key=value answers of a gateway use (libhdlc control-frames.md, "State"):
/// one <c>key=value</c> per line, lines ended by LF. The value is everything after the FIRST
/// <c>=</c>, so it may hold spaces and <c>=</c> (a WiFi network called "My net=5G"). A line
/// without <c>=</c>, or with nothing before it, is skipped. A key given twice keeps the last value.
/// </summary>
public static class KeyValueLines
{
    /// <summary>
    /// Read the lines of a text into a table.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="values">Receives each key and its value; keys are compared exactly.</param>
    public static void Read(string text, Dictionary<string, string> values)
    {
        int at = 0;
        while (at < text.Length)
        {
            int end = text.IndexOf('\n', at);
            if (end < 0)
            {
                end = text.Length;
            }
            int stop = end;
            if (stop > at && text[stop - 1] == '\r')
            {
                stop--;
            }
            int eq = text.IndexOf('=', at, stop - at);
            if (eq > at)
            {
                values[text.Substring(at, eq - at)] = text.Substring(eq + 1, stop - eq - 1);
            }
            at = end + 1;
        }
    }
}
