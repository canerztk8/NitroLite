using System.IO;
using System.Text.Json.Nodes;
using NitroLite.Core;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The one-time clearing of saved "none" mode routes (issue 3): an earlier build could save "none" after a pipe write
/// that changed nothing. Proven routes are never touched.
/// </summary>
public class ModeRouteNoneMigrationTests
{
    private const string FlagKey = "none_mode_routes_cleared";

    private static string TempPath() =>
        Path.Combine(Path.GetTempPath(), $"nl-routes-{Guid.NewGuid():N}", "settings.json");

    private static void Cleanup(string path)
    {
        try { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); } catch { }
    }

    private static void WriteOldFile(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var settings = new AppSettings();
        settings.ModeRoutes = new Dictionary<string, string>
        {
            ["AN16-61|1.53"] = "none",
            ["B|2"] = "frame+pipe",
            ["C|3"] = "frame+pipe+windows"
        };
        SettingsManager.SaveSettingsAtomic(path, settings);

        // A file from a build that predates the repair has no such key.
        var root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        root.Remove(FlagKey);
        File.WriteAllText(path, root.ToJsonString());
    }

    private static bool? FlagOnDisk(string path) =>
        JsonNode.Parse(File.ReadAllText(path))!.AsObject()[FlagKey]?.GetValue<bool>();

    [Fact]
    public void OldFile_NoneIsRemovedOnce_ProvenRoutesStay_AndTheFlagIsWritten()
    {
        var path = TempPath();
        try
        {
            WriteOldFile(path);

            var loaded = SettingsManager.LoadSettings(path).Settings;

            Assert.False(loaded.ModeRoutes.ContainsKey("AN16-61|1.53"));
            Assert.Equal("frame+pipe", loaded.ModeRoutes["B|2"]);
            Assert.Equal("frame+pipe+windows", loaded.ModeRoutes["C|3"]);
            Assert.True(loaded.NoneModeRoutesCleared);
            Assert.True(FlagOnDisk(path));
            Assert.DoesNotContain("\"none\"", File.ReadAllText(path), StringComparison.Ordinal);
        }
        finally { Cleanup(path); }
    }

    [Fact]
    public void SecondLaunch_DoesNotRemoveANoneSavedAfterTheRepair()
    {
        var path = TempPath();
        try
        {
            WriteOldFile(path);
            var first = SettingsManager.LoadSettings(path).Settings;
            first.ModeRoutes = new Dictionary<string, string>(first.ModeRoutes) { ["AN16-61|1.53"] = "none" };
            SettingsManager.SaveSettingsAtomic(path, first);

            var second = SettingsManager.LoadSettings(path).Settings;

            Assert.Equal("none", second.ModeRoutes["AN16-61|1.53"]);
        }
        finally { Cleanup(path); }
    }

    [Fact]
    public void NewInstall_AndCodeBuiltObjects_AreNotRepaired()
    {
        var path = TempPath();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var fresh = SettingsManager.LoadSettings(path).Settings; // no file: defaults
            Assert.True(fresh.NoneModeRoutesCleared);
            fresh.ModeRoutes = new Dictionary<string, string> { ["X|1"] = "none" };
            SettingsManager.SaveSettingsAtomic(path, fresh);
            Assert.Equal("none", SettingsManager.LoadSettings(path).Settings.ModeRoutes["X|1"]);

            var built = new AppSettings { ModeRoutes = new Dictionary<string, string> { ["Y|1"] = "none" } };
            Assert.Null(built.NoneModeRoutesCleared);
            SettingsManager.SaveSettingsAtomic(path, built);
            Assert.True(FlagOnDisk(path));
            Assert.Equal("none", SettingsManager.LoadSettings(path).Settings.ModeRoutes["Y|1"]);
        }
        finally { Cleanup(path); }
    }
}
