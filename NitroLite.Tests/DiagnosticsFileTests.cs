using System;
using System.Linq;
using NitroLite.Core.Hardware;
using Xunit;

namespace NitroLite.Tests;

/// <summary>The saved report file: the whole report, then the scrubbed tail of the application log.</summary>
public class DiagnosticsFileTests
{
    [Fact]
    public void TheFileHoldsTheReportAndOnlyTheLastLinesOfTheLogInACodeBlock()
    {
        var log = string.Join("\n", Enumerable.Range(1, 10).Select(i => $"line {i}"));
        var file = DiagnosticsFile.Compose("### Report\n| a | b |", log, maxLogLines: 3);

        Assert.StartsWith("### Report\n| a | b |", file);
        Assert.Contains("## Application log (last 3 lines)\n\n```\nline 8\nline 9\nline 10\n```", file);
        Assert.DoesNotContain("line 7", file);
    }

    [Fact]
    public void TheLogIsScrubbedOfProfilesAndMachineName()
    {
        var user = Environment.UserName;
        var machine = Environment.MachineName;
        var log = $"opened C:\\Users\\{user}\\AppData\\Local\\x\nhost {machine} answered";
        var file = DiagnosticsFile.Compose($"report C:\\Users\\{user}\\r", log);

        Assert.DoesNotContain($"Users\\{user}", file, StringComparison.OrdinalIgnoreCase);
        if (machine.Length >= 3) Assert.DoesNotContain(machine, file, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<user>", file);
    }

    [Fact]
    public void AFenceInsideTheLogCannotCloseTheBlock()
    {
        var file = DiagnosticsFile.Compose("r", "a\n```\nb");

        Assert.Equal(2, file.Split("```").Length - 1);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \n ")]
    public void NoLogSaysSo(string? log)
    {
        var file = DiagnosticsFile.Compose("### Report", log);

        Assert.Contains("no log available", file);
        Assert.StartsWith("### Report", file);
        Assert.DoesNotContain("```", file);
    }

    [Fact]
    public void TheLogLosesSerialsAndGuidsButTheReportKeepsItsClassGuids()
    {
        const string guid = "{2E6B3CE2-6A58-4AF2-8767-4640CA8A38E3}";
        var file = DiagnosticsFile.Compose($"| Acer classes | AcerGenericEvent {guid} |", $"probe serialnumber=ABC123 id 7A4DDFE7-5B5D-40B4-8595-4408E0CC7F56 ok");

        Assert.DoesNotContain("ABC123", file);
        Assert.DoesNotContain("7A4DDFE7", file);
        Assert.Contains(guid, file);
    }

    [Fact]
    public void ARotatedLogFillsUpAShortCurrentOne()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"nl-old-{Guid.NewGuid():N}.old");
        try
        {
            System.IO.File.WriteAllText(path, "old 1\nold 2\n");
            var current = string.Join("\n", Enumerable.Range(1, 1500).Select(i => $"new {i}"));
            var combined = DiagnosticsFile.Compose("Report", DiagnosticsFile.ReadWithRotated(current, path, DiagnosticsFile.DefaultLogLines));
            Assert.Contains("old 1\nold 2\nnew 1\n", combined);
            Assert.Contains("new 1500\n", combined);
            Assert.Equal("old 1\nold 2\nnew 1\n", DiagnosticsFile.ReadWithRotated("new 1\n", path, 400));
            Assert.Equal("new 1\n", DiagnosticsFile.ReadWithRotated("new 1\n", path, 1));
            Assert.Equal("old 1\nold 2\n", DiagnosticsFile.ReadWithRotated(null, path, 400));
            Assert.Equal("new 1\n", DiagnosticsFile.ReadWithRotated("new 1\n", path + ".missing", 400));
        }
        finally { System.IO.File.Delete(path); }
    }
}
