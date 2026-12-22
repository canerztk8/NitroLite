using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Wmi;
using NitroLite.Desktop;
using NitroLite.Linux;
using NitroLite.Windows.Core;
using Xunit;

namespace NitroLite.Tests;

// The "data files, log, backup" findings of the 2026-12-08 security audit (packet C+F), one finding per test:
// DATA-20, DATA-21, DATA-22, DATA-23, DATA-24, BUG-04, BUG-06, BUG-07, BUG-08, SEC-37, TEST-16 and TEST-24.

/// <summary>Records what the Core asks the platform to protect instead of touching a security descriptor.</summary>
internal sealed class RecordingProtection : IUserDataFileProtection
{
    private readonly ConcurrentQueue<string> _calls = new();

    public string? ProtectDirectory(string directory) => Record("dir", directory);

    public string? ProtectFile(string path) => Record("file", path);

    public string? ProtectLogFile(string path) => Record("log", path);

    private string? Record(string kind, string path)
    {
        _calls.Enqueue(kind + ":" + path);
        return null; // protected
    }

    public bool Saw(string kind, string path) => _calls.Contains($"{kind}:{path}");

    public IReadOnlyList<string> Calls => _calls.ToArray();
}

/// <summary>TEST-24: two in-memory copies of one settings file, one of them inside the other's exclusive window.</summary>
public class DataIntegritySettingsTests
{
    [Fact]
    public void ASaveThatLandsInsideAnotherWritersExclusiveWindow_FailsWhole_AndLeavesTheFileAsItWas()
    {
        var folder = DataIntegrityFolders.New("nl-settings-");
        try
        {
            var path = Path.Combine(folder, "settings.json");

            // Two copies of one file, as the window and a one-shot command each hold one.
            var writer = SettingsManager.LoadSettings(path).Settings;
            var staleCopy = SettingsManager.LoadSettings(path).Settings;

            writer.Language = "de";
            SettingsManager.SaveSettingsAtomic(path, writer);
            writer.Theme = AppTheme.Dark;
            SettingsManager.SaveSettingsAtomic(path, writer);
            Assert.Equal("de", SettingsManager.LoadSettings(path).Settings.Language);

            // The other writer holds the target exclusively for a moment, as a save in flight, an editor or a virus
            // scanner does, and this writer's save lands inside that window.
            using (var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                writer.Language = "es";
                var failure = Record.Exception(() => SettingsManager.SaveSettingsAtomic(path, writer));
                Assert.True(failure is IOException or UnauthorizedAccessException, failure?.ToString());
            }

            // Atomic: nothing half-written and no temporary file left behind; the file is still the previous save,
            // whole, and the backup is still the save before that one.
            Assert.Empty(Directory.GetFiles(folder, "*.tmp.*"));
            var onDisk = SettingsManager.LoadSettings(path).Settings;
            Assert.Equal("de", onDisk.Language);
            Assert.Equal(AppTheme.Dark, onDisk.Theme);
            var backup = SettingsManager.LoadSettings(path + ".bak").Settings;
            Assert.Equal("de", backup.Language);
            Assert.NotEqual(AppTheme.Dark, backup.Theme);

            // An in-memory copy does not see what another writer put on disk, which is why a copy that means to save
            // reads the file again first; a save from such a fresh copy then goes through.
            Assert.NotEqual(AppTheme.Dark, staleCopy.Theme);
            // A language the app has a catalogue for: anything else is replaced by the default on save.
            var fresh = SettingsManager.LoadSettings(path).Settings;
            fresh.Language = "ru";
            SettingsManager.SaveSettingsAtomic(path, fresh);
            Assert.Equal("ru", SettingsManager.LoadSettings(path).Settings.Language);
            Assert.Empty(Directory.GetFiles(folder, "*.tmp.*"));
        }
        finally
        {
            DataIntegrityFolders.Delete(folder);
        }
    }
}

internal static class DataIntegrityFolders
{
    public static string New(string prefix)
    {
        var path = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    public static void Delete(string path)
    {
        // A read-only file inside would stop the delete; the sweep test leaves one on purpose.
        foreach (var file in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
        {
            try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
        }
        try { Directory.Delete(path, recursive: true); } catch { }
    }

    public static string Hex(int seed) => (seed.ToString("x8", CultureInfo.InvariantCulture) + "0123456789abcdef0123456789abcdef")[..32];

    public static void Age(string path, DateTime lastWriteUtc)
    {
        if (Directory.Exists(path)) Directory.SetLastWriteTimeUtc(path, lastWriteUtc);
        else File.SetLastWriteTimeUtc(path, lastWriteUtc);
    }
}

/// <summary>
/// The log, its protection and what it says about lines it could not write. Shares the "AppLogFile" collection with
/// the other log tests: they delete and rotate the one log file the test run writes to.
/// </summary>
[Collection("AppLogFile")]
public class DataIntegrityLogTests
{
    private static string ReadEverything()
    {
        var text = AppLog.ReadAllText() ?? "";
        var rotated = AppLog.LogFilePath + ".old";
        return File.Exists(rotated) ? File.ReadAllText(rotated) + text : text;
    }

    private static string From(string text, string marker)
    {
        var at = text.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(at >= 0, $"{marker} is not in the log");
        return text[at..];
    }

    // ---------------------------------------------------------------- DATA-24

    [Fact]
    public void ALogFileHeldByAnotherProcess_KeepsTheLinesQueued_AndSaysHowOftenTheWriteFailed()
    {
        var marker = "writefail-" + Guid.NewGuid().ToString("N");
        var log = AppLog.LogFilePath;
        AppLog.Info(marker + "-open");

        // The sidecar lock is free, so the lock is taken and the write itself is what fails: a file held without
        // sharing is the disk-full / virus-scanner case of the finding.
        using (var held = new FileStream(log, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            for (var i = 0; i < 30; i++) AppLog.Info(marker, i.ToString(CultureInfo.InvariantCulture));
            Assert.NotNull(AppLog.LastWriteError);
        }

        AppLog.Flush();

        var text = From(ReadEverything(), marker + "-open");
        for (var i = 0; i < 30; i++) Assert.Contains($"{marker}:\n{i}\n", text);
        Assert.Null(AppLog.LastWriteError);

        // The lines were not lost, but the outage is on record, and the back-off kept thirty calls from turning into
        // thirty failed writes: without it every call would have tried the disk again.
        var warning = Regex.Match(text, @"The log file could not be written:[^\n]*\n[^\n]*attempts=(\d+) lost=(\d+)");
        Assert.True(warning.Success, text[..Math.Min(text.Length, 2000)]);
        Assert.Equal("0", warning.Groups[2].Value);
        Assert.InRange(int.Parse(warning.Groups[1].Value, CultureInfo.InvariantCulture), 1, 3);
    }

    [Fact]
    public void LinesLostWhileTheFileWasUnwritable_AreCountedOnTheirOwn()
    {
        var marker = "writeoverflow-" + Guid.NewGuid().ToString("N");
        AppLog.Info(marker + "-open");

        using (var held = new FileStream(AppLog.LogFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            for (var i = 0; i < 200; i++) AppLog.Info(marker, i.ToString(CultureInfo.InvariantCulture));
        }

        AppLog.Flush();

        var text = From(ReadEverything(), marker + "-open");
        Assert.Contains("The log file could not be written", text);
        var warning = Regex.Match(text, @"The log file could not be written:[^\n]*\n[^\n]*attempts=\d+ lost=(\d+)");
        Assert.True(warning.Success);
        var lost = int.Parse(warning.Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.InRange(lost, 100, 199);

        // The queue held its 64 lines, the newest of them survived and the oldest gave way.
        var written = text.Split(marker + ":").Length - 1;
        Assert.InRange(written, 60, 66);
        Assert.Contains(marker + ":\n199\n", text);
        Assert.DoesNotContain(marker + ":\n0\n", text);

        // A full queue while the file was unwritable is not a lock contention: that counter stays untouched.
        Assert.DoesNotContain("Log lines were dropped", text);
    }

    [Fact]
    public void TheBackOffAfterAFailedWrite_GrowsAndIsCapped()
    {
        Assert.Equal(1000, AppLog.WriteFailureBackoffMs(1));
        Assert.Equal(2000, AppLog.WriteFailureBackoffMs(2));
        Assert.Equal(4000, AppLog.WriteFailureBackoffMs(3));
        Assert.Equal(32000, AppLog.WriteFailureBackoffMs(6));
        Assert.Equal(60000, AppLog.WriteFailureBackoffMs(7));
        Assert.Equal(60000, AppLog.WriteFailureBackoffMs(40));
    }

    // ---------------------------------------------------------------- DATA-22 (a): the label

    [Fact]
    public void ANewLogFileAndItsLockFile_AreHandedToThePlatformProtection()
    {
        var protection = new RecordingProtection();
        var previous = UserDataFileProtection.Current;
        UserDataFileProtection.Current = protection;
        try
        {
            var log = AppLog.LogFilePath;
            File.Delete(log);
            File.Delete(log + ".lock");

            AppLog.Info("label-" + Guid.NewGuid().ToString("N"));

            Assert.True(protection.Saw("log", log), string.Join(" | ", protection.Calls));
            Assert.True(protection.Saw("file", log + ".lock"), string.Join(" | ", protection.Calls));
        }
        finally
        {
            UserDataFileProtection.Current = previous;
        }
    }

    [Fact]
    public void ALogThatAlreadyHasContent_IsNotLabelledAgainOnEveryAppend()
    {
        var protection = new RecordingProtection();
        var previous = UserDataFileProtection.Current;
        UserDataFileProtection.Current = protection;
        try
        {
            AppLog.Info("label-" + Guid.NewGuid().ToString("N"));
            AppLog.Info("label-" + Guid.NewGuid().ToString("N"));
            AppLog.Info("label-" + Guid.NewGuid().ToString("N"));

            Assert.DoesNotContain(protection.Calls, c => c.StartsWith("log:", StringComparison.Ordinal));
        }
        finally
        {
            UserDataFileProtection.Current = previous;
        }
    }

    [Fact]
    public void AnAtomicWrite_HandsItsTemporaryFileToThePlatformProtection()
    {
        var protection = new RecordingProtection();
        var previous = UserDataFileProtection.Current;
        UserDataFileProtection.Current = protection;
        try
        {
            var folder = DataIntegrityFolders.New("nl-atomic-");
            try
            {
                var path = Path.Combine(folder, "settings.json");
                AtomicFile.WriteAllText(path, "{}");

                // The temporary file is what gets the label, before the rename carries it over the target.
                var labelled = protection.Calls.Where(c => c.StartsWith("file:" + folder, StringComparison.OrdinalIgnoreCase)).ToList();
                Assert.NotEmpty(labelled);
                Assert.All(labelled, call => Assert.False(File.Exists(call[5..]))); // renamed over the target
                Assert.True(File.Exists(path));
            }
            finally
            {
                DataIntegrityFolders.Delete(folder);
            }
        }
        finally
        {
            UserDataFileProtection.Current = previous;
        }
    }

    [Fact]
    public void TheDataFolder_IsHandedToThePlatformProtectionWhenItIsResolved()
    {
        var protection = new RecordingProtection();
        var previous = UserDataFileProtection.Current;
        UserDataFileProtection.Current = protection;
        try
        {
            AppPaths.ForgetDataDirectoryForTesting();

            var folder = AppPaths.DataDirectory;

            Assert.True(Directory.Exists(folder));
            Assert.Null(AppPaths.DataDirectoryError);
            Assert.True(protection.Saw("dir", folder), string.Join(" | ", protection.Calls));
        }
        finally
        {
            UserDataFileProtection.Current = previous;
        }
    }

    // ---------------------------------------------------------------- SEC-37 and DATA-22 (a): the real descriptors

    [Fact]
    public void OnWindows_ANewLogFileIsOpenOnlyToTheUserSystemAndAdministrators()
    {
        if (!OperatingSystem.IsWindows()) return;

        // What the Windows entry point installs before anything else runs.
        var previous = UserDataFileProtection.Current;
        UserDataFileProtection.Current = new WindowsUserDataFileProtection();
        try
        {
            var log = AppLog.LogFilePath;
            File.Delete(log);
            AppLog.Info("acl-" + Guid.NewGuid().ToString("N"));

            AssertPrivateLog(log);
        }
        finally
        {
            UserDataFileProtection.Current = previous;
        }
    }

    private static void AssertPrivateLog(string log)
    {
        var security = new FileInfo(log).GetAccessControl();
        Assert.True(security.AreAccessRulesProtected, "the log still inherits whatever its folder grants");

        using var identity = WindowsIdentity.GetCurrent();
        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            identity.User!.Value,
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null).Value,
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null).Value
        };
        var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier));
        Assert.NotEmpty(rules);
        foreach (FileSystemAccessRule rule in rules)
        {
            Assert.Contains(((SecurityIdentifier)rule.IdentityReference).Value, allowed);
        }
    }

    [Fact]
    public void OnWindows_TheMediumLabelIsWrittenWhereItIsAskedFor()
    {
        if (!OperatingSystem.IsWindows()) return;

        var folder = DataIntegrityFolders.New("nl-label-");
        try
        {
            var path = Path.Combine(folder, "settings.json");
            File.WriteAllText(path, "{}");

            Assert.Null(WindowsUserDataFileProtection.SetMediumLabelForTesting(path));

            var label = WindowsUserDataFileProtection.ReadIntegrityLabel(path);
            Assert.True(label != null, "label SDDL: " + WindowsUserDataFileProtection.ReadIntegrityLabelText(path));
            Assert.Equal("S-1-16-8192", label);
        }
        finally
        {
            DataIntegrityFolders.Delete(folder);
        }
    }

    // ---------------------------------------------------------------- DATA-23: what the sweep reports

    [Fact]
    public void ASweepThatCannotRemoveSomething_SaysSoInTheLog()
    {
        if (!OperatingSystem.IsWindows()) return;

        var temp = DataIntegrityFolders.New("nl-sweep-");
        try
        {
            var stage = Path.Combine(temp, "NitroLite-stage-" + DataIntegrityFolders.Hex(7));
            Directory.CreateDirectory(stage);
            var readOnly = Path.Combine(stage, "payload.dll");
            File.WriteAllText(readOnly, "x");
            File.SetAttributes(readOnly, FileAttributes.ReadOnly);
            DataIntegrityFolders.Age(stage, DateTime.UtcNow.AddDays(-2));

            var report = UpdateService.SweepCrashLeftovers(DataIntegrityFolders.New("nl-sweep-data-"), temp, DateTime.UtcNow);

            var failure = Assert.Single(report.Failed);
            Assert.Contains(stage, failure, StringComparison.OrdinalIgnoreCase);
            Assert.True(Directory.Exists(stage));
            var log = AppLog.ReadAllText() ?? "";
            Assert.Contains("The crash leftovers could not be removed", log);
        }
        finally
        {
            DataIntegrityFolders.Delete(temp);
        }
    }
}

/// <summary>DATA-23: the startup sweep of what a hard shutdown leaves behind.</summary>
public class DataIntegritySweepTests
{
    private static void Touch(string path, DateTime lastWriteUtc)
    {
        File.WriteAllText(path, "leftover");
        DataIntegrityFolders.Age(path, lastWriteUtc);
    }

    [Fact]
    public void TheSweepRemovesOurOwnOldLeftovers_AndNothingElse()
    {
        var data = DataIntegrityFolders.New("nl-sweep-data-");
        var temp = DataIntegrityFolders.New("nl-sweep-temp-");
        try
        {
            var now = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);
            var old = now.AddHours(-3);
            var hex = DataIntegrityFolders.Hex;

            // The data folder: an interrupted atomic write, next to what must stay.
            var staleTemp = Path.Combine(data, "settings.json.tmp." + hex(1));
            Touch(staleTemp, old);
            var freshTemp = Path.Combine(data, "settings.json.tmp." + hex(2));
            Touch(freshTemp, now.AddMinutes(-1));
            var foreign = Path.Combine(data, "notes.tmp.txt");
            Touch(foreign, old);
            var shortTemp = Path.Combine(data, "settings.json.tmp.0123");
            Touch(shortTemp, old);
            var folderNamedLikeATemp = Path.Combine(data, "fan.tmp." + hex(3));
            Directory.CreateDirectory(folderNamedLikeATemp);
            DataIntegrityFolders.Age(folderNamedLikeATemp, old);
            var settings = Path.Combine(data, "settings.json");
            Touch(settings, old);

            // %TEMP%: a cut-off download and a cut-off staging folder, next to what must stay.
            var oldZip = Path.Combine(temp, "NitroLite-update-" + hex(4) + ".zip");
            Touch(oldZip, now.AddDays(-2));
            var freshZip = Path.Combine(temp, "NitroLite-update-" + hex(5) + ".zip");
            Touch(freshZip, now.AddHours(-1));
            var oldStage = Path.Combine(temp, "NitroLite-stage-" + hex(6));
            Directory.CreateDirectory(oldStage);
            Touch(Path.Combine(oldStage, "NitroLite.dll"), now.AddDays(-2));
            DataIntegrityFolders.Age(oldStage, now.AddDays(-2));
            var freshStage = Path.Combine(temp, "NitroLite-stage-" + hex(7));
            Directory.CreateDirectory(freshStage);
            DataIntegrityFolders.Age(freshStage, now.AddHours(-1));
            var foreignZip = Path.Combine(temp, "someone-else.zip");
            Touch(foreignZip, old);
            var oddZip = Path.Combine(temp, "NitroLite-update-" + hex(8)[..31] + ".zip");
            Touch(oddZip, old);
            var zipWithoutExtension = Path.Combine(temp, "NitroLite-update-" + hex(9));
            Touch(zipWithoutExtension, old);
            var stageText = Path.Combine(temp, "NitroLite-stage-" + hex(10) + ".txt");
            Touch(stageText, old);

            var report = UpdateService.SweepCrashLeftovers(data, temp, now);

            Assert.Equal(3, report.Removed);
            Assert.Equal(0, report.InUse);
            Assert.Empty(report.Failed);
            Assert.False(File.Exists(staleTemp));
            Assert.False(File.Exists(oldZip));
            Assert.False(Directory.Exists(oldStage));

            foreach (var kept in new[] { freshTemp, foreign, shortTemp, settings, freshZip, foreignZip, oddZip,
                         zipWithoutExtension, stageText })
            {
                Assert.True(File.Exists(kept), kept + " was removed");
            }

            foreach (var kept in new[] { freshStage, folderNamedLikeATemp })
            {
                Assert.True(Directory.Exists(kept), kept + " was removed");
            }
        }
        finally
        {
            DataIntegrityFolders.Delete(data);
            DataIntegrityFolders.Delete(temp);
        }
    }

    [Fact]
    public void AnEntryAnotherProcessIsUsing_IsLeftAlone_AndCountedAsSuch()
    {
        var temp = DataIntegrityFolders.New("nl-sweep-temp-");
        try
        {
            var now = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);
            var inUse = Path.Combine(temp, "NitroLite-update-" + DataIntegrityFolders.Hex(11) + ".zip");
            Touch(inUse, now.AddDays(-2));

            using (var held = new FileStream(inUse, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var report = UpdateService.SweepCrashLeftovers(DataIntegrityFolders.New("nl-sweep-data-"), temp, now);

                Assert.Equal(1, report.InUse);
                Assert.Equal(0, report.Removed);
                Assert.Empty(report.Failed);
            }

            Assert.True(File.Exists(inUse));
        }
        finally
        {
            DataIntegrityFolders.Delete(temp);
        }
    }

    [Fact]
    public void AFolderThatIsNotThere_IsNotAnError()
    {
        // The default entry point resolves the data folder and %TEMP% itself, and the sweep never throws, not even
        // for a folder that is not there.
        var report = UpdateService.SweepCrashLeftovers(
            Path.Combine(Path.GetTempPath(), "nl-sweep-missing-" + Guid.NewGuid().ToString("N")),
            Path.Combine(Path.GetTempPath(), "nl-sweep-missing-" + Guid.NewGuid().ToString("N")),
            DateTime.UtcNow);

        Assert.NotNull(report);
        Assert.Equal(0, report.Removed);
    }
}

/// <summary>BUG-04: a backup carries no state that only makes sense on the machine that wrote it.</summary>
public class DataIntegrityBackupTests
{
    [Fact]
    public void Restore_DoesNotBringBackTheGameSessionOrTheBatteryRefreshRateOfTheOldMachine()
    {
        var folder = DataIntegrityFolders.New("nl-backup-");
        try
        {
            var backup = Path.Combine(folder, "backup.json");
            var settingsPath = Path.Combine(folder, "settings.json");
            var settings = new AppSettings
            {
                Language = "de",
                SchoolModeEnabled = true,
                RefreshRateBeforeBattery = 165,
                GameSessionRecovery = new GameSessionRecoveryState { IsActive = true, SavedMode = OperatingMode.Turbo }
            };
            Assert.True(BackupService.Create(backup, settings, null, null, "v1.4.3").Success);

            var result = BackupService.Restore(backup, settingsPath, null, null);

            Assert.True(result.Success, result.Error);
            var restored = SettingsManager.LoadSettings(settingsPath).Settings;
            Assert.Null(restored.GameSessionRecovery);
            Assert.Null(restored.RefreshRateBeforeBattery);
            Assert.False(restored.SchoolModeEnabled);

            // Everything that is a preference rather than a record of this machine still comes back.
            Assert.Equal("de", restored.Language);
        }
        finally
        {
            DataIntegrityFolders.Delete(folder);
        }
    }

    [Fact]
    public void Restore_DropsTheCapabilitiesTheOldMachineHadSwitchedOff()
    {
        var folder = DataIntegrityFolders.New("nl-backup-");
        try
        {
            var backup = Path.Combine(folder, "backup.json");
            var settingsPath = Path.Combine(folder, "settings.json");
            var settings = new AppSettings
            {
                Language = "de",
                CapabilitySessionFailures = new Dictionary<string, int>
                {
                    [ReadBackPolicy.FanSpeed] = 2,
                    [ReadBackPolicy.KeyboardLighting] = 3
                },
                DisabledCapabilities = [ReadBackPolicy.KeyboardLighting]
            };
            Assert.True(BackupService.Create(backup, settings, null, null, "v1.4.3").Success);

            var result = BackupService.Restore(backup, settingsPath, null, null);

            Assert.True(result.Success, result.Error);
            var restored = SettingsManager.LoadSettings(settingsPath).Settings;

            // A capability the other machine had switched off is a record of that machine, like the counters above it:
            // restored here it would be a feature turned off before it was ever tried, and only a rescan would bring
            // it back. Both lists are dropped together.
            Assert.Empty(restored.DisabledCapabilities);
            Assert.Empty(restored.CapabilitySessionFailures);
            Assert.Equal("de", restored.Language);
        }
        finally
        {
            DataIntegrityFolders.Delete(folder);
        }
    }
}

/// <summary>BUG-06: a backup that records only the NitroSenseLauncher task is still something to put back.</summary>
public class DataIntegrityDebloatTests
{
    private static DebloatService ServiceWith(string json, Action<string> captureScript)
    {
        var path = Path.Combine(DataIntegrityFolders.New("nl-debloat-"), "debloat_backup_state.json");
        File.WriteAllText(path, json);
        var service = new DebloatService { BackupStateFilePath = path };
        service.PowerShellRunner = (script, _) =>
        {
            captureScript(script);
            return Task.FromResult(0);
        };
        return service;
    }

    [Theory]
    [InlineData("Ready", "Enable-ScheduledTask")]
    [InlineData("Disabled", "Disable-ScheduledTask")]
    public async Task ABackupThatRecordsOnlyTheLauncherTask_CanBeRestored(string recordedState, string expectedCmdlet)
    {
        string? script = null;
        var service = ServiceWith($"{{\"Task:NitroSenseLauncher\":\"{recordedState}\"}}", s => script = s);

        Assert.True(service.HasRestorableBackup());
        Assert.True(await service.RestoreTier1ServicesAsync(), service.LastError);

        Assert.NotNull(script);
        Assert.Contains(expectedCmdlet + " -TaskName 'NitroSenseLauncher'", script);
        // A successful restore consumes the record, as it does for a service backup.
        Assert.False(File.Exists(service.BackupStateFilePath));
    }

    [Theory]
    [InlineData("Bogus")]
    [InlineData("")]
    public async Task ATaskRecordedInAnUnknownState_StillHasNothingToRestore(string recordedState)
    {
        string? script = null;
        var service = ServiceWith($"{{\"Task:NitroSenseLauncher\":\"{recordedState}\"}}", s => script = s);

        Assert.False(service.HasRestorableBackup());
        Assert.False(await service.RestoreTier1ServicesAsync());
        Assert.Equal(DebloatService.NoBackupMessage, service.LastError);
        Assert.Null(script);
        Assert.True(File.Exists(service.BackupStateFilePath));
    }

    [Fact]
    public async Task AServiceBackup_StillRestoresAsBefore()
    {
        string? script = null;
        var service = ServiceWith("{\"Task:NitroSenseLauncher\":\"Ready\",\"ASMSvc\":\"Automatic\"}", s => script = s);
        service.ServiceStartupTypeQuerySeam = _ => "Automatic";

        Assert.True(await service.RestoreTier1ServicesAsync(), service.LastError);
        Assert.Contains("Start-Service", script);
    }
}

/// <summary>BUG-07 and BUG-08: the in-memory preset list and the file on disk never disagree.</summary>
public class DataIntegrityRgbPresetTests
{
    private static readonly List<string> Leds = new() { "#112233", "#112233", "#112233", "#112233" };

    [Fact]
    public void ANewPresetThatCouldNotBeWritten_IsNotLeftInTheList()
    {
        var folder = DataIntegrityFolders.New("nl-rgb-");
        try
        {
            // A folder where the file should be: the write cannot succeed.
            var path = Path.Combine(folder, "rgb_presets.json");
            Directory.CreateDirectory(path);
            var service = new RgbProfileService(path);

            Assert.ThrowsAny<IOException>(() => service.SaveCustomPreset("Mine", "STATIC", 5, 3, 1, "#112233", Leds));
            Assert.DoesNotContain(service.GetPresets(), p => p.Name == "Mine");
        }
        finally
        {
            DataIntegrityFolders.Delete(folder);
        }
    }

    [Fact]
    public void AnExistingPresetWhoseNewValuesCouldNotBeWritten_KeepsItsOldValues()
    {
        var folder = DataIntegrityFolders.New("nl-rgb-");
        try
        {
            var path = Path.Combine(folder, "rgb_presets.json");
            var service = new RgbProfileService(path);
            service.SaveCustomPreset("Mine", "STATIC", 5, 3, 1, "#112233", Leds);

            // The file turns into something the save cannot replace.
            File.Delete(path);
            Directory.CreateDirectory(path);

            Assert.ThrowsAny<IOException>(() => service.SaveCustomPreset("Mine", "BREATHING", 9, 5, 2, "#778899", Leds));

            var preset = service.GetPresets().Single(p => p.Name == "Mine");
            Assert.Equal("STATIC", preset.Effect);
            Assert.Equal(5, preset.Brightness);
            Assert.Equal("#112233", preset.Color);
        }
        finally
        {
            DataIntegrityFolders.Delete(folder);
        }
    }

    [Fact]
    public void ANullElementInThePresetFile_DoesNotHideThePresetsAfterIt()
    {
        var folder = DataIntegrityFolders.New("nl-rgb-");
        try
        {
            var path = Path.Combine(folder, "rgb_presets.json");
            File.WriteAllText(path, "[null,{\"Name\":\"Second\",\"Effect\":\"STATIC\",\"Brightness\":4}]");

            var service = new RgbProfileService(path);

            Assert.Null(service.LoadError);
            Assert.Contains(service.GetPresets(), p => p.Name == "Second" && p.Brightness == 4);
            Assert.True(File.Exists(path), "a readable file was set aside as if it were corrupt");
        }
        finally
        {
            DataIntegrityFolders.Delete(folder);
        }
    }
}

/// <summary>DATA-20 and TEST-16: what the diagnostics archive may carry.</summary>
public class DataIntegrityDiagnosticsTests
{
    private static CapabilitySnapshot Snapshot(string profilePath) => new()
    {
        ProfileId = "AN16-41",
        ProfileSource = "embedded",
        CacheKey = "AN16-41|1.27",
        ProfileNotes = "from " + Path.Combine(profilePath, "NitroLite", "profiles.user.json"),
        Capabilities = new[]
        {
            HardwareProbeResult.Failed(CapabilitySnapshot.MuxSwitch,
                Path.Combine(profilePath, "NitroLite", "cache.bin") + ": access denied")
        }
    };

    private static DeviceCapabilities Capabilities(string profilePath, string userName) => new()
    {
        Keyboard = new KeyboardCapability
        {
            DeviceName = "Keyboard of " + userName,
            ZoneCount = 4,
            Effects = new[] { new KeyboardEffect { Name = Path.Combine(profilePath, "effect") } }
        },
        FanMode = FanMode.Auto
    };

    private static Dictionary<string, string> ReadEntries(string zipPath)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            entries[entry.FullName] = reader.ReadToEnd();
        }
        return entries;
    }

    /// <summary>
    /// The three names an archive must not carry, each asserted only where the scrubber can recognise it: a profile
    /// folder always, an account name or a machine name only when it is long enough to be a name and not a common word.
    /// </summary>
    private static void AssertCarriesNothingPersonal(IEnumerable<KeyValuePair<string, string>> entries)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var userName = Environment.UserName;
        var machine = Environment.MachineName;
        bool nameIsScrubbed = Redaction.ScrubUserName("x " + userName + " y") != "x " + userName + " y";
        bool machineIsScrubbed = Redaction.ScrubMachineName(machine) != machine;

        foreach (var (name, text) in entries)
        {
            Assert.DoesNotContain(profile, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(JsonSerializer.Serialize(profile)[1..^1], text, StringComparison.OrdinalIgnoreCase);
            if (nameIsScrubbed) Assert.DoesNotContain(userName, text, StringComparison.OrdinalIgnoreCase);
            if (machineIsScrubbed) Assert.DoesNotContain(machine, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static (string Settings, string Log) PersonalFiles(string folder)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var settings = JsonSerializer.Serialize(new
        {
            theme = "dark",
            library = new[] { Path.Combine(profile, "Games", "Game.exe") },
            owner = Environment.UserName,
            host = Environment.MachineName
        });
        var log = $"INFO Settings: saved {Path.Combine(profile, "AppData", "Local", "NitroLite", "settings.json")}"
                  + $" for {Environment.UserName} on {Environment.MachineName}\n\n";
        var settingsPath = Path.Combine(folder, "settings.json");
        var logPath = Path.Combine(folder, "nitrolite.log");
        File.WriteAllText(settingsPath, settings);
        File.WriteAllText(logPath, log);
        return (settingsPath, logPath);
    }

    [Fact]
    public void TheWindowsArchive_CarriesNoUserNameProfilePathOrMachineName_InAnyEntry()
    {
        var folder = DataIntegrityFolders.New("nl-diag-");
        try
        {
            var (settingsPath, logPath) = PersonalFiles(folder);
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            var zip = DiagnosticsBundle.Create(folder, Snapshot(profile), Capabilities(profile, Environment.UserName), settingsPath, logPath);

            var entries = ReadEntries(zip);
            Assert.Equal(5, entries.Count);
            AssertCarriesNothingPersonal(entries);

            // The three entries that used to go in raw are the ones that carry the planted strings.
            Assert.Contains(CapabilitySnapshot.MuxSwitch, entries["capabilities.json"]);
            Assert.Contains("<user>", entries["capabilities.json"]);
            Assert.Contains("KEYBOARD", entries["hardware-report.txt"]);
            Assert.Contains("<user>", entries["hardware-report.txt"]);
            Assert.Contains("<user>", entries["system.txt"]);
            Assert.Equal("INFO Settings: saved", entries["nitrolite.log"][..("INFO Settings: saved".Length)]);
            Assert.Contains("<user>", entries["nitrolite.log"]);
            Assert.Contains("<user>", entries["settings.json"]);
        }
        finally
        {
            DataIntegrityFolders.Delete(folder);
        }
    }

    [Fact]
    public void BuildEntries_LeavesNothingPersonalInTheThreeReports()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var entries = DiagnosticsBundle.BuildEntries(Snapshot(profile), Capabilities(profile, Environment.UserName));

        Assert.Equal(3, entries.Count);
        AssertCarriesNothingPersonal(entries.Select(e => new KeyValuePair<string, string>(e.Name, e.Content)));
    }

    [Fact]
    public void TheLinuxArchive_CarriesNoUserNameProfilePathOrMachineName_InAnyEntry()
    {
        var folder = DataIntegrityFolders.New("nl-diag-linux-");
        var output = DataIntegrityFolders.New("nl-diag-linux-out-");
        try
        {
            var (settingsPath, logPath) = PersonalFiles(folder);
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var report = "# NitroLite — Linux hardware report\n\n- Profile: " + Redaction.Scrub(profile) + "\n";

            var zip = new LinuxDiagnosticsService(() => report).CreateBundle(output, logPath, settingsPath);

            var entries = ReadEntries(zip);
            Assert.Contains("system.txt", entries.Keys);
            Assert.Contains("hardware-report.md", entries.Keys);
            Assert.Equal(4, entries.Count);
            AssertCarriesNothingPersonal(entries);
            Assert.Contains("<user>", entries["nitrolite.log"]);
            Assert.Contains("<user>", entries["settings.json"]);
        }
        finally
        {
            DataIntegrityFolders.Delete(folder);
            DataIntegrityFolders.Delete(output);
        }
    }

    // ---------------------------------------------------------------- TEST-16: the serial number

    private const string Serial = "NBQLJTEST01";

    /// <summary>
    /// What SMBIOS answers, with the serial in every class that carries one: Win32_BIOS.SerialNumber,
    /// Win32_ComputerSystemProduct.IdentifyingNumber, and the signed-in account in Win32_ComputerSystem.UserName.
    /// </summary>
    private static IReadOnlyList<IReadOnlyDictionary<string, object?>> SmbiosRows(string select)
    {
        Dictionary<string, object?>[] rows = select.Contains("Win32_ComputerSystem", StringComparison.Ordinal)
            ? new[]
            {
                new Dictionary<string, object?>
                {
                    ["Manufacturer"] = "Acer", ["Model"] = "Nitro AN16-41", ["SystemFamily"] = "Acer Nitro 16",
                    ["UserName"] = Environment.UserName, ["IdentifyingNumber"] = Serial
                }
            }
            : select.Contains("Win32_BIOS", StringComparison.Ordinal)
                ? new[]
                {
                    new Dictionary<string, object?>
                    {
                        ["Manufacturer"] = "INSYDE Corp.", ["SMBIOSBIOSVersion"] = "INSYDE Corp. V1.27", ["SerialNumber"] = Serial
                    }
                }
                : select.Contains("Win32_Processor", StringComparison.Ordinal)
                    ? new[] { new Dictionary<string, object?> { ["Manufacturer"] = "AuthenticAMD", ["Name"] = "AMD Ryzen 7 7840HS" } }
                    : new[] { new Dictionary<string, object?> { ["Product"] = "Sierra_PEH" } };
        return rows;
    }

    private static DeviceIdentity FakeIdentity()
    {
        var identity = SmbiosProbe.Read(SmbiosRows);

        Assert.Equal("Acer", identity.Manufacturer);
        Assert.Equal("AN16-41", identity.ModelCode);
        Assert.False(identity.IsEmpty);
        return identity;
    }

    [Fact]
    public void ASerialNumberInSmbios_NeitherReachesTheIdentityNorAnyReport()
    {
        var identity = FakeIdentity();

        // The identity has no member a serial could sit in, and nothing it holds is one.
        Assert.Null(typeof(DeviceIdentity).GetProperty("SerialNumber"));
        Assert.Null(typeof(DeviceIdentity).GetProperty("IdentifyingNumber"));
        Assert.DoesNotContain(Serial, JsonSerializer.Serialize(identity));

        var text = HardwareReport.BuildText(identity: identity);
        var json = HardwareReport.BuildJson(identity: identity);
        var markdown = HardwareReport.BuildMarkdown(CapabilityProbe.Probe(identity, ProfileCatalog.Load()), identity: identity);

        Assert.Contains("Nitro AN16-41", text);
        Assert.Contains("AN16-41", json);
        Assert.Contains("Nitro AN16-41", markdown);
        Assert.DoesNotContain(Serial, text + json + markdown);
        Assert.DoesNotContain("SerialNumber", text + json + markdown);
        Assert.DoesNotContain("IdentifyingNumber", text + json + markdown);
    }
}

/// <summary>DATA-21: what the entry point does with a --cli command while another NitroLite is running.</summary>
public class DataIntegrityCliTests
{
    [Theory]
    [InlineData("optimize")]
    [InlineData("uninstall-cleanup")]
    [InlineData("retry-mode-route")]
    [InlineData("UNINSTALL-CLEANUP")]
    public void ACommandThatChangesTheSettings_IsRefusedWhileAnotherInstanceRuns(string command)
    {
        Assert.Equal(CliRunningPolicy.Refuse, CliTaskRunner.PolicyWhileAnotherInstanceRuns(command, anotherInstanceRunning: true));
    }

    [Theory]
    [InlineData("fix-lighting")]
    [InlineData("fix-services")]
    [InlineData("restore-mux")]
    [InlineData("restore-optimize")]
    [InlineData("undo-repair")]
    public void AHardwareOnlyCommand_StillRuns_ButDoesNotSaveTheSettingsOfTheRunningWindow(string command)
    {
        Assert.Equal(CliRunningPolicy.RunWithoutSavingSettings, CliTaskRunner.PolicyWhileAnotherInstanceRuns(command, anotherInstanceRunning: true));
    }

    [Fact]
    public void WithNoOtherInstance_EveryCommandRunsAndSaves()
    {
        Assert.All(CliTaskRunner.Commands,
            command => Assert.Equal(CliRunningPolicy.Run, CliTaskRunner.PolicyWhileAnotherInstanceRuns(command, anotherInstanceRunning: false)));
    }

    [Fact]
    public void EveryCommandIsEitherRefusedOrRuns_WhileAnotherInstanceIsRunning()
    {
        Assert.All(CliTaskRunner.Commands, command => Assert.NotEqual(
            CliRunningPolicy.Run, CliTaskRunner.PolicyWhileAnotherInstanceRuns(command, anotherInstanceRunning: true)));
        Assert.Equal(3, CliTaskRunner.SettingsChangingCommands.Length);
        Assert.All(CliTaskRunner.SettingsChangingCommands, command => Assert.True(CliTaskRunner.IsKnownCommand(command)));
    }

    [Fact]
    public void TheRefusalAndTheUnsavedSettingsNotice_AreTranslatedInEveryLanguage()
    {
        const string unsaved = "Ayarlar kaydedilemedi: {0}";
        foreach (var code in new[] { "en", "de", "es", "hi", "id", "pt-BR", "pt-PT", "ru", "zh" })
        {
            var catalogue = Loc.LoadCatalog(code);
            Assert.True(catalogue.ContainsKey(CliTaskRunner.RefusedWhileRunningSource), code + " lacks the refusal");
            Assert.True(catalogue.ContainsKey(unsaved), code + " lacks the unsaved-settings notice");
            Assert.True(catalogue.ContainsKey(CliTaskRunner.RefusedWhileSavingSource), code + " lacks the save refusal");
        }
    }

    [Fact]
    public void ASaveThatFindsAWindowStartedWhileTheCommandRan_IsRefused_AndLeavesTheFileAlone()
    {
        // The window was not there when the command started, so the decision taken at the top of the run is Run; it is
        // there now. Seconds pass between the two (uninstall-cleanup walks several steps), and a save written on the
        // strength of the earlier look would be undone by the window's next one.
        var policy = CliTaskRunner.PolicyWhileAnotherInstanceRuns("uninstall-cleanup", anotherInstanceRunning: false);
        Assert.Equal(CliRunningPolicy.Run, policy);

        var writes = 0;
        var outcome = CliTaskRunner.SaveSettingsAfterCommand(policy, anotherInstanceRunning: true, () => writes++);

        Assert.Equal(CliSettingsSave.Refused, outcome);
        Assert.Equal(0, writes);
    }

    [Fact]
    public void ASaveThatFindsNoWindow_WritesTheSettingsOnce()
    {
        var writes = 0;
        var outcome = CliTaskRunner.SaveSettingsAfterCommand(CliRunningPolicy.Run, anotherInstanceRunning: false, () => writes++);

        Assert.Equal(CliSettingsSave.Saved, outcome);
        Assert.Equal(1, writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHardwareOnlyCommand_NeverWritesTheSettingsFile(bool anotherInstanceRunning)
    {
        // The command changes no setting. Writing this process's copy of the file over the one the window keeps is
        // the very loss the refusal exists to prevent, and it would happen with no window open as well.
        var writes = 0;
        var outcome = CliTaskRunner.SaveSettingsAfterCommand(
            CliRunningPolicy.RunWithoutSavingSettings, anotherInstanceRunning, () => writes++);

        Assert.Equal(CliSettingsSave.Skipped, outcome);
        Assert.Equal(0, writes);
    }

    [Fact]
    public void NoCommandWritesTheSettingsWhileAnotherInstanceIsRunning()
    {
        Assert.All(CliTaskRunner.Commands, command =>
        {
            var writes = 0;
            var outcome = CliTaskRunner.SaveSettingsAfterCommand(
                CliTaskRunner.PolicyWhileAnotherInstanceRuns(command, anotherInstanceRunning: true),
                anotherInstanceRunning: true, () => writes++);

            Assert.NotEqual(CliSettingsSave.Saved, outcome);
            Assert.Equal(0, writes);
        });
    }

    [Fact]
    public void ASaveThatFails_IsHandedToTheCaller_NotCountedAsSaved()
    {
        Exception? reported = null;
        var outcome = CliTaskRunner.SaveSettingsAfterCommand(CliRunningPolicy.Run, anotherInstanceRunning: false,
            () => throw new UnauthorizedAccessException("read-only folder"), ex => reported = ex);

        Assert.Equal(CliSettingsSave.Failed, outcome);
        Assert.IsType<UnauthorizedAccessException>(reported);
    }
}
