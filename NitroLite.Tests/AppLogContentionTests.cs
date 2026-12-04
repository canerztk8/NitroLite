using System.Diagnostics;
using System.IO;
using System.Text;
using NitroLite.Core;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The log is shared with the elevated worker through a sidecar lock file. A write that cannot get the lock must not
/// freeze the caller (it can be the UI thread) and must not lose the line.
/// </summary>
[Collection("AppLogFile")]
public class AppLogContentionTests
{
    private static string LockPath => AppLog.LogFilePath + ".lock";

    private static string ReadEverything()
    {
        string text = AppLog.ReadAllText() ?? "";
        var rotated = AppLog.LogFilePath + ".old";
        return File.Exists(rotated) ? File.ReadAllText(rotated) + text : text;
    }

    [Fact]
    public void ALockHeldElsewhere_DoesNotBlockTheCallerForLong_AndTheLineIsWrittenOnceItIsFree()
    {
        string marker = "contended-" + Guid.NewGuid().ToString("N");
        AppLog.Info(marker + "-open"); // makes sure the directory and the file exist
        var held = new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            var watch = Stopwatch.StartNew();
            for (int i = 0; i < 5; i++) AppLog.Info(marker, i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            watch.Stop();

            Assert.True(watch.ElapsedMilliseconds < 400, $"5 contended writes took {watch.ElapsedMilliseconds} ms");
            // The lock is honoured: nothing reaches the file while the other process holds it.
            Assert.DoesNotContain(marker + ":", ReadEverything());
        }
        finally { held.Dispose(); }

        AppLog.Flush();

        string text = ReadEverything();
        for (int i = 0; i < 5; i++) Assert.Contains($"{marker}:\n{i}\n", text);
        // Order is kept: the deferred lines go out oldest first.
        Assert.True(text.IndexOf($"{marker}:\n0\n", StringComparison.Ordinal) <
                    text.IndexOf($"{marker}:\n4\n", StringComparison.Ordinal));
    }

    [Fact]
    public void TheDeferredQueueIsBounded_AndSaysHowManyLinesItDropped()
    {
        string marker = "overflow-" + Guid.NewGuid().ToString("N");
        AppLog.Info(marker + "-open");
        var held = new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            for (int i = 0; i < 500; i++) AppLog.Info(marker, i.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        finally { held.Dispose(); }

        AppLog.Flush();

        string text = ReadEverything();
        int written = text.Split(marker + ":").Length - 1;
        Assert.InRange(written, 1, 499);
        Assert.Contains("499\n", text[text.IndexOf(marker + ":\n", StringComparison.Ordinal)..]); // the newest survives
        Assert.Contains("dropped", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Rotation_SeesTheRealFileSize_EveryTime()
    {
        string marker = "rotate-" + Guid.NewGuid().ToString("N");
        var log = AppLog.LogFilePath;
        for (int round = 0; round < 2; round++)
        {
            AppLog.Info(marker + "-seed" + round);
            using (var stream = new FileStream(log, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                stream.Write(Encoding.UTF8.GetBytes(new string('x', 1024 * 1024 + 10)));

            AppLog.Info(marker + "-after" + round);

            Assert.True(new FileInfo(log).Length < 4096, $"round {round}: the log was not rotated");
            Assert.True(new FileInfo(log + ".old").Length > 1024 * 1024);
            Assert.Contains(marker + "-after" + round, AppLog.ReadAllText() ?? "");
        }
    }

    [Fact]
    public void RedactionAndTheLineFormat_AreUnchanged()
    {
        string marker = "format-" + Guid.NewGuid().ToString("N");
        AppLog.Warn(marker, @"opened C:\Users\" + Environment.UserName + @"\secret.txt");

        string text = ReadEverything();
        int at = text.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(at > 0);
        Assert.Matches(@"\[\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\] WARN $", text[..at][^30..].Replace("\n", ""));
        Assert.DoesNotContain(@"\Users\" + Environment.UserName, text[at..], StringComparison.OrdinalIgnoreCase);
    }
}

[CollectionDefinition("AppLogFile", DisableParallelization = true)]
public class AppLogFileGroup { }
