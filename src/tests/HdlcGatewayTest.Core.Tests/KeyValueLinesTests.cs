// KEY VALUE LINES TESTS - the one reader behind the HELLO and STATE answers.
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen

using NUnit.Framework;

namespace HdlcGatewayTest.Core.Tests;

[TestFixture]
public sealed class KeyValueLinesTests
{
    private static Dictionary<string, string> Read(string text)
    {
        Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.Ordinal);
        KeyValueLines.Read(text, values);
        return values;
    }

    [Test]
    public void Lines_EndedByLf_OrCrLf_AndALastLineWithoutOne()
    {
        Dictionary<string, string> v = Read("a=1\nb=two\r\nc=3");

        Assert.That(v.Count, Is.EqualTo(3));
        Assert.That(v["a"], Is.EqualTo("1"));
        Assert.That(v["b"], Is.EqualTo("two"), "the CR is not part of the value");
        Assert.That(v["c"], Is.EqualTo("3"));
    }

    [Test]
    public void Value_IsEverythingAfterTheFirstEquals_SpacesAndEqualsIncluded()
    {
        Dictionary<string, string> v = Read("ssid=My net=5G\nip=\nname= padded \n");

        Assert.That(v["ssid"], Is.EqualTo("My net=5G"));
        Assert.That(v["ip"], Is.EqualTo(string.Empty), "an empty value is a value: the key is there");
        Assert.That(v["name"], Is.EqualTo(" padded "), "spaces are kept as sent");
    }

    [Test]
    public void LinesWithoutAKey_AreSkipped_AndTheLastOfTwoWins()
    {
        Dictionary<string, string> v = Read("no equals here\n=nokey\n\nk=first\nk=second\n");

        Assert.That(v.Count, Is.EqualTo(1));
        Assert.That(v["k"], Is.EqualTo("second"));
    }

    [Test]
    public void EmptyText_GivesNothing()
    {
        Assert.That(Read(string.Empty).Count, Is.EqualTo(0));
        Assert.That(Read("\n\r\n").Count, Is.EqualTo(0));
    }
}
