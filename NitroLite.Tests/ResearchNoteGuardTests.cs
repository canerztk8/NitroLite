using System.IO;
using System.Text;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The research notes under <c>scripts/research</c> are read by an owner who copies their blocks into a
/// PowerShell window, so the shape of a block is part of what a note says: a fix and its undo in one block
/// undo each other the moment both are pasted, and a recommendation that is only a personal note of the
/// owner has to say so where the summary table is read. Both were found by an audit and fixed by hand; these
/// two tests keep them from sliding back.
/// </summary>
public class ResearchNoteGuardTests
{
    [Fact]
    public void MuxReport_KeepsTheRollbackInABlockOfItsOwn()
    {
        var blocks = FencedBlocks("mux_analysis_report.md");

        // Pasting the whole block that turns the switch on must not turn it off again at its end.
        var forward = Assert.Single(blocks, block => block.Contains("-Value 1 -Type DWord", StringComparison.Ordinal));
        Assert.DoesNotContain("Remove-ItemProperty", forward, StringComparison.Ordinal);
        Assert.DoesNotContain("-Value $previous", forward, StringComparison.Ordinal);

        // The undo is its own block, and it refuses to run in a fresh window where $previous is not set.
        var rollback = Assert.Single(blocks, block => block.Contains("Remove-ItemProperty", StringComparison.Ordinal));
        Assert.Contains("-Value $previous", rollback, StringComparison.Ordinal);
        Assert.Contains("Get-Variable -Name previous", rollback, StringComparison.Ordinal);
        Assert.Contains("Restart-Service", rollback, StringComparison.Ordinal);
    }

    [Fact]
    public void FpsReport_MarksTheOwnersPersonalRecommendationsInTheSummaryTable()
    {
        var lines = File.ReadAllLines(Path.Combine(RepoRoot(), "scripts", "research", "fps_analysis_report.md"));

        // The summary table is what a reader skims; the two personal notes are marked there and explained
        // under it, next to the notes that already open their own recommendations.
        var item5 = Assert.Single(lines, line => line.Contains("5. Memory Integrity", StringComparison.Ordinal));
        Assert.Contains("MEDIUM*", item5, StringComparison.Ordinal);
        var item12 = Assert.Single(lines, line => line.Contains("12. Add Windows Defender Game Exclusions", StringComparison.Ordinal));
        Assert.Contains("LOW*", item12, StringComparison.Ordinal);

        var legend = Assert.Single(lines, line => line.Contains("not a recommendation for readers", StringComparison.Ordinal)
            && line.Contains("5 and 12", StringComparison.Ordinal));
        Assert.StartsWith("`*`", legend.TrimStart(), StringComparison.Ordinal);
    }

    /// <summary>The fenced code blocks of a note, in order, without their fences: the undo of the MUX note is
    /// only a block of its own if a fence closes the fix before it opens.</summary>
    private static List<string> FencedBlocks(string file)
    {
        var path = Path.Combine(RepoRoot(), "scripts", "research", file);
        var blocks = new List<string>();
        var current = new StringBuilder();
        var open = false;
        foreach (var line in File.ReadAllLines(path))
        {
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                if (open) blocks.Add(current.ToString());
                current.Clear();
                open = !open;
                continue;
            }
            if (open) current.AppendLine(line);
        }
        Assert.False(open, "a code block is left open in " + file);
        return blocks;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NitroLite.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("NitroLite.sln was not found above the test folder.");
    }
}
