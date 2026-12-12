using System;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// A read that keeps failing on a machine without the Acer service or the WMI helper must not fill the log: the log
/// turns over at about 1 MB, and the "last warnings" summary in the report would show only this one line.
/// </summary>
public class CommandHistoryLogTests
{
    private sealed class Clock
    {
        public long Now = 1;
        public void Advance(TimeSpan by) => Now += (long)(by.TotalSeconds * System.Diagnostics.Stopwatch.Frequency);
    }

    // Letters only: the log scrubber masks anything that looks like a GUID or a long number.
    private static string Marker(string prefix)
    {
        var rng = new Random();
        var chars = new char[16];
        for (int i = 0; i < chars.Length; i++) chars[i] = (char)('a' + rng.Next(26));
        return prefix + new string(chars);
    }

    private static int Count(string marker, string title)
    {
        AppLog.Flush();
        var text = AppLog.ReadAllText() ?? "";
        return Regex.Count(text, Regex.Escape(title) + @"[^\r\n]*(\r?\n[^\r\n]*)?" + Regex.Escape(marker));
    }

    [Fact]
    public async Task AReadThatKeepsFailing_IsLoggedOnce_NotEveryMinute()
    {
        var clock = new Clock();
        var history = new CommandHistory(() => clock.Now);
        var marker = Marker("spam");

        for (int i = 0; i < 120; i++)
        {
            await history.TraceAsync(() => Task.FromResult<MonitorData?>(null), marker, "GetTelemetryAsync");
            clock.Advance(TimeSpan.FromSeconds(61));
        }

        Assert.Equal(1, Count(marker, "Hardware command unanswered or refused"));
        Assert.Contains("GetTelemetryAsync | 120 | 120", history.Describe());
    }

    [Fact]
    public async Task AReadThatRecoversAndFailsAgain_LogsEachChange()
    {
        var clock = new Clock();
        var history = new CommandHistory(() => clock.Now);
        var marker = Marker("flip");

        await history.TraceAsync(() => Task.FromResult<MonitorData?>(null), marker, "GetTelemetryAsync");
        await history.TraceAsync(() => Task.FromResult<MonitorData?>(new MonitorData()), marker, "GetTelemetryAsync");
        await history.TraceAsync(() => Task.FromResult<MonitorData?>(new MonitorData()), marker, "GetTelemetryAsync");
        await history.TraceAsync(() => Task.FromResult<MonitorData?>(null), marker, "GetTelemetryAsync");

        Assert.Equal(2, Count(marker, "Hardware command unanswered or refused"));
        Assert.Equal(1, Count(marker, "Hardware command answering again"));
    }

    [Fact]
    public async Task EveryRefusedWrite_IsStillLogged()
    {
        var clock = new Clock();
        var history = new CommandHistory(() => clock.Now);
        var marker = Marker("write");

        await history.TraceAsync(() => Task.FromResult(false), marker, "SetFanSpeedAsync");
        clock.Advance(TimeSpan.FromSeconds(61));
        await history.TraceAsync(() => Task.FromResult(false), marker, "SetFanSpeedAsync");

        Assert.Equal(2, Count(marker, "Hardware command unanswered or refused"));
    }
}
