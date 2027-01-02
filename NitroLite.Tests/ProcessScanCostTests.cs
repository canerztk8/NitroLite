using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using NitroLite.Core;
using NitroLite.Windows;
using Xunit;

namespace NitroLite.Tests;

/// <summary>The game poll's scan runs every five seconds: what it costs, and that making it cheap changed no answer.</summary>
public class ProcessScanCostTests
{
    private static readonly string[] Names =
    [
        "cs2", "CS2", "cs2.exe", "Cyberpunk2077", "game.v2", "game", "game.v2.exe", ".exe", "a.", "İstanbul",
        "istanbul", "ıstanbul", "Oyun-çŞğ", "游戏", "  padded  ", "dir/cs2", @"dir\cs2.exe", "c:cs2", "x", ""
    ];

    [Fact]
    public void Matches_AnswersAsTheStringBasedComparisonDid()
    {
        var paths = new[] { "" }.Concat(Names.Select(n => @"C:\Games\" + n)).Append("/usr/bin/cs2").ToArray();
        foreach (var name in Names)
        foreach (var path in paths)
        foreach (var exeName in Names.Append(" cs2.exe\t").Append(new string('n', 300)))
        {
            var process = new RunningProcess(1, name, path);
            Assert.True(Reference(process, exeName) == process.Matches(exeName), $"'{name}' '{path}' '{exeName}'");
        }
    }

    [Fact]
    public void Matches_AProcessWithNoPath_AllocatesNothing()
    {
        // 17 rules against a few hundred processes, every five seconds: a string per comparison was most of the scan.
        var process = new RunningProcess(1, "explorer", "");
        Assert.False(process.Matches("nogame.exe")); // warm-up

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10_000; i++) process.Matches("nogame.exe");
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 1_000, $"{allocated} bytes for 10,000 comparisons");
    }

    // ---------------------------------------------------------------- which rule and which process win

    [Fact]
    public async Task Poll_PicksTheSameRuleAndProcessAsComparingEveryPair()
    {
        string[] processNames = ["explorer", "cs2", "CS2", "game", "game.v2", "İstanbul", "游戏", "a.", "x", "padded"];
        string[] paths = ["", @"C:\g\cs2.exe", @"C:\g\Real.exe", "/usr/bin/native", @"C:\g\game.v2.exe", @"C:\g\.exe"];
        string[] rules =
        [
            "cs2", "cs2.exe", "Real.exe", "real", "native.exe", "game", "game.v2", "game.v2.exe", "istanbul",
            "İSTANBUL.exe", "游戏.EXE", "a.", " x.exe ", "padded.bin", ".exe", "absent.exe"
        ];
        var random = new Random(1234);
        int matched = 0;

        for (int round = 0; round < 500; round++)
        {
            var table = Enumerable.Range(1, random.Next(1, 7))
                .Select(pid => new RunningProcess(pid, Pick(processNames), Pick(paths))).ToList();
            var settings = new AppSettings
            {
                GameProfiles = Enumerable.Range(0, random.Next(1, 4))
                    .Select(_ => new GameProfile { ExeName = Pick(rules) }).ToList()
            };

            var expected = settings.GameProfiles
                .Where(rule => !GameProfileService.IsNonGameExecutable(rule.ExeName))
                .SelectMany(rule => table.Where(p => p.Matches(rule.ExeName)).Select(p => (rule, p.Pid)))
                .FirstOrDefault();

            var scanner = new TableScanner(table);
            var service = new GameProfileService(scanner, settings);
            var result = await service.PollAsync();

            Assert.Same(expected.rule, result.Profile);
            if (expected.rule == null) continue;

            matched++;
            await service.PollAsync(); // asks about the process the session started on
            Assert.Equal(expected.Pid, scanner.AskedPid);
        }

        Assert.InRange(matched, 100, 499); // both outcomes were exercised

        string Pick(string[] from) => from[random.Next(from.Length)];
    }

    private sealed class TableScanner(IReadOnlyList<RunningProcess> table) : IProcessScanner
    {
        public int AskedPid;

        public IReadOnlyList<RunningProcess> Scan() => table;

        public bool? StillRunning(int processId, string exeName)
        {
            AskedPid = processId;
            return true;
        }
    }

    [Fact]
    public async Task Poll_WithNoGameRunning_BuildsNoStringPerComparison()
    {
        var table = Enumerable.Range(1, 5_000).Select(i => new RunningProcess(i, "process" + i, "")).ToList();
        var settings = new AppSettings
        {
            GameProfiles = Enumerable.Range(0, 17).Select(i => new GameProfile { ExeName = $"nogame{i}.exe" }).ToList()
        };
        var service = new GameProfileService(new TableScanner(table), settings);
        await service.PollAsync(); // warm-up

        long before = GC.GetTotalAllocatedBytes(precise: true);
        await service.PollAsync();

        // Loose, because other tests allocate meanwhile: a string per rule per process was 3.7 MB.
        Assert.True(GC.GetTotalAllocatedBytes(precise: true) - before < 2_000_000);
    }

    // ---------------------------------------------------------------- the SystemBasicProcessInformation reader

    [Fact]
    public void BasicList_ListsWhatTheToolhelpSnapshotLists_InTheSameOrder()
    {
        var before = WindowsProcessTable.ToolhelpSnapshot()!;
        var basic = BasicProcessList.Live.Read();
        var after = WindowsProcessTable.ToolhelpSnapshot()!;

        // Documented from 26100.4770, and the revision is not visible to a version check.
        if (basic == null && Environment.OSVersion.Version.Build <= 26100) return;
        Assert.NotNull(basic);

        // Only processes alive across all three reads can be compared.
        var stable = before.Intersect(after).ToHashSet();
        Assert.True(stable.Count > 10);
        Assert.Equal(before.Where(stable.Contains), basic!.Where(stable.Contains));
        var seen = before.Concat(after).ToHashSet();
        Assert.True(basic!.Count(row => !seen.Contains(row)) < 10);
    }

    [Fact]
    public void BasicList_NamesAreTrimmedAndStemmedLikeToolhelpRows()
    {
        var table = new FakeTable(
            (0, ""), (4, "System"), (8, "cs2.exe"), (12, "Game.EXE"), (16, "game.v2.exe"), (20, "Oyun-çŞğİı-游戏.exe"),
            (24, new string('u', 126) + ".exe"), (26, new string('w', 127) + ".exe"), (28, new string('v', 400)), (32, "  padded.exe  "), (36, ".exe"),
            (40, "cut\0off.exe"), (44, ""), (-1, "ghost.exe"), (48, "cs2.exe"), (52, "notes.txt"));

        var rows = new BasicProcessList(table.Query).Read()!;

        Assert.Equal(
            [
                new(4, "System"), new(8, "cs2"), new(12, "Game"), new(16, "game.v2"), new(20, "Oyun-çŞğİı-游戏"),
                new(24, new string('u', 126)),
                // Longer than 130: cut like a Toolhelp row, which leaves part of the extension behind.
                new(26, new string('w', 127) + ".ex"), new(28, new string('v', 130)), new(32, "padded"), new(40, "cut"),
                new(48, "cs2"), new WindowsProcessRow(52, "notes.txt")
            ],
            rows);
    }

    [Fact]
    public void BasicList_GrowsABufferThatIsTooSmall_EvenWhenTheTableGrowsMeanwhile()
    {
        var table = new FakeTable(Many(1_000));
        var list = new BasicProcessList((byte[] buffer, out int length) =>
        {
            int status = table.Query(buffer, out length);
            // Processes start between the refusal and the retry.
            if (table.Calls == 1) table.Rows = Many(5_000);
            return status;
        });

        var rows = list.Read()!;

        Assert.Equal(5_000, rows.Count);
        Assert.Equal(new WindowsProcessRow(20_000, "process4999"), rows[^1]);
        Assert.True(table.Calls is >= 2 and <= BasicProcessList.MaxAttempts);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(int.MaxValue)]
    public void BasicList_ATooSmallAnswerThatNeverEnds_IsGivenUpOn(int claimed)
    {
        int calls = 0;
        var list = new BasicProcessList((byte[] _, out int length) =>
        {
            calls++;
            length = claimed;
            return BasicProcessList.StatusInfoLengthMismatch;
        });

        Assert.Null(list.Read());
        Assert.InRange(calls, 1, BasicProcessList.MaxAttempts);
    }

    [Theory]
    [InlineData(BasicProcessList.StatusInvalidInfoClass)]
    [InlineData(BasicProcessList.StatusNotImplemented)]
    public void BasicList_Unsupported_FallsBackToToolhelp_AndIsNotAskedAgain(int status)
    {
        int calls = 0;
        var list = new BasicProcessList((byte[] _, out int length) =>
        {
            calls++;
            length = 0;
            return status;
        });

        for (int i = 0; i < 2; i++)
        {
            var rows = WindowsProcessTable.Snapshot(list);
            Assert.Contains(rows!, row => row.Pid == Environment.ProcessId);
        }

        Assert.Equal(1, calls);
    }

    [Fact]
    public void BasicList_AMissingEntryPoint_ReadsAsUnavailable()
    {
        int calls = 0;
        var list = new BasicProcessList((byte[] _, out int length) =>
        {
            calls++;
            throw new EntryPointNotFoundException();
        });

        Assert.Null(list.Read());
        Assert.Null(list.Read());
        Assert.Equal(1, calls);
    }

    [Fact]
    public void BasicList_APassingFailure_IsTriedAgainNextScan()
    {
        var table = new FakeTable((4, "System"));
        var list = new BasicProcessList((byte[] buffer, out int length) =>
        {
            int status = table.Query(buffer, out length);
            return table.Calls == 1 ? unchecked((int)0xC000009A) : status; // STATUS_INSUFFICIENT_RESOURCES
        });

        Assert.Null(list.Read());
        Assert.Single(list.Read()!);
    }

    // The first entry is "first.exe" at offset 0; its name starts at 48 and the second entry at 72.
    [Theory]
    [InlineData("next inside its own header", 0, 4, 8)]
    [InlineData("next past the end", 0, 4, 100_000)]
    [InlineData("next negative as signed", 0, 4, -8)]
    [InlineData("next leaves half an entry", 0, 4, 120)]
    [InlineData("name longer than the buffer", 32, 2, 60_000)]
    [InlineData("odd name length", 32, 2, 7)]
    [InlineData("name before the buffer", 40, 8, -64)]
    [InlineData("name past the buffer", 40, 8, 1_000_000)]
    public void BasicList_ABufferThatPointsOutsideItself_IsRejected(string what, int offset, int size, long value)
    {
        var table = new FakeTable((4, "first.exe"), (8, "second.exe"))
        {
            Corrupt = buffer =>
            {
                var field = buffer.AsSpan(offset);
                if (size == 2) BinaryPrimitives.WriteUInt16LittleEndian(field, (ushort)value);
                else if (size == 4) BinaryPrimitives.WriteInt32LittleEndian(field, (int)value);
                else BinaryPrimitives.WriteInt64LittleEndian(field,
                    Marshal.UnsafeAddrOfPinnedArrayElement(buffer, 0) + (nint)value);
            }
        };

        Assert.True(new BasicProcessList(table.Query).Read() == null, what);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(40)]
    [InlineData(90)]           // cuts the second entry off
    [InlineData(10_000_000)]   // more than the buffer holds
    public void BasicList_AReturnLengthThatDoesNotFit_IsRejected(int reported)
    {
        var table = new FakeTable((4, "first.exe"), (8, "second.exe"));
        var list = new BasicProcessList((byte[] buffer, out int length) =>
        {
            table.Query(buffer, out _);
            length = reported;
            return 0;
        });

        Assert.Null(list.Read());
    }

    [Fact]
    public void BasicList_AnUnchangedTable_ReusesTheNamesAndCostsOnlyTheRows()
    {
        var table = new FakeTable(Many(300));
        var list = new BasicProcessList(table.Query);
        var first = list.Read()!;

        long before = GC.GetAllocatedBytesForCurrentThread();
        var second = list.Read()!;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Same(first[0].Name, second[0].Name);
        // 16 bytes a row plus the fake's own strings would be far more than this if names were rebuilt.
        Assert.True(allocated < 8_000, $"{allocated} bytes for 300 rows");
    }

    private static (long, string)[] Many(int count) =>
        Enumerable.Range(0, count).Select(i => ((long)(4 * (i + 1)), $"process{i}.exe")).ToArray();

    /// <summary>The system call over a made-up table, laid out as SYSTEM_BASICPROCESS_INFORMATION on 64-bit.</summary>
    private sealed class FakeTable(params (long Pid, string Name)[] rows)
    {
        public (long Pid, string Name)[] Rows = rows;
        public Action<byte[]>? Corrupt;
        public int Calls;

        public int Query(byte[] buffer, out int length)
        {
            Calls++;
            length = 0;
            foreach (var row in Rows) length += Size(row.Name);
            if (length > buffer.Length) return BasicProcessList.StatusInfoLengthMismatch;

            nint origin = Marshal.UnsafeAddrOfPinnedArrayElement(buffer, 0);
            int at = 0;
            for (int i = 0; i < Rows.Length; i++)
            {
                var (pid, name) = Rows[i];
                var entry = buffer.AsSpan(at, Size(name));
                entry.Clear();
                BinaryPrimitives.WriteInt32LittleEndian(entry, i == Rows.Length - 1 ? 0 : entry.Length);
                BinaryPrimitives.WriteInt64LittleEndian(entry[8..], pid);
                BinaryPrimitives.WriteUInt16LittleEndian(entry[32..], (ushort)(name.Length * 2));
                BinaryPrimitives.WriteInt64LittleEndian(entry[40..], name.Length == 0 ? 0 : origin + at + 48);
                MemoryMarshal.AsBytes(name.AsSpan()).CopyTo(entry[48..]);
                at += entry.Length;
            }

            Corrupt?.Invoke(buffer);
            return 0;
        }

        private static int Size(string name) => 48 + (name.Length * 2 + 2 + 7) / 8 * 8;
    }

    /// <summary><see cref="RunningProcess.Matches"/> as it was written with strings.</summary>
    private static bool Reference(RunningProcess process, string exeName)
    {
        if (string.IsNullOrWhiteSpace(exeName)) return false;

        var wanted = exeName.Trim();
        var fileName = process.FileName;
        if (fileName.Equals(wanted, StringComparison.OrdinalIgnoreCase)) return true;
        if (process.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)) return true;

        var wantedStem = Path.GetFileNameWithoutExtension(wanted);
        if (wantedStem.Length == 0) return false;

        return Path.GetFileNameWithoutExtension(fileName).Equals(wantedStem, StringComparison.OrdinalIgnoreCase) ||
               process.Name.Equals(wantedStem, StringComparison.OrdinalIgnoreCase);
    }
}
