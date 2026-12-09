using System.Diagnostics;
using System.IO;
using NitroLite.Core;
using Xunit;

namespace NitroLite.Tests;

public class SystemToolsServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "nl_tools_test_" + Guid.NewGuid().ToString("N"));

    public SystemToolsServiceTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        SystemToolsService.ElevatedRunnerSeam = null;
        try { File.Delete(SystemToolsService.OptimizeBackupPath); } catch { }
        try { Directory.Delete(_tempDir, true); } catch { }

        // Nothing here owns a finalizer; the suppression is the shape the analyzer requires.
        GC.SuppressFinalize(this);
    }

    /// <summary>Runs an action with the elevated runner replaced by a capture, and returns the script it built.</summary>
    private static async Task<string> CaptureScriptAsync(Func<Task> action)
    {
        string? captured = null;
        SystemToolsService.ElevatedRunnerSeam = script =>
        {
            captured = script;
            return Task.FromResult(0);
        };
        await action();
        Assert.NotNull(captured);
        return captured!;
    }

    [Fact]
    public async Task FixKeyboardLightingAsync_SuccessWhenRunnerReturnsZero()
    {
        SystemToolsService.ElevatedRunnerSeam = script =>
        {
            Assert.Contains("AcerLightingService", script);
            return Task.FromResult(0);
        };

        var result = await SystemToolsService.FixKeyboardLightingAsync();
        Assert.True(result.Success);
        Assert.Contains("başarıyla", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FixKeyboardLightingAsync_FailsWhenRunnerReturnsNonZero()
    {
        SystemToolsService.ElevatedRunnerSeam = _ => Task.FromResult(1);

        var result = await SystemToolsService.FixKeyboardLightingAsync();
        Assert.False(result.Success);
        Assert.Contains("onarılamadı", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FixKeyboardLightingAsync_PutsThePreviousServiceImageBackWhenTheRepairFails()
    {
        var script = await CaptureScriptAsync(() => SystemToolsService.FixKeyboardLightingAsync());

        Assert.Contains("$oldImage", script);
        Assert.Contains("Set-ItemProperty -LiteralPath $svcKey -Name 'ImagePath' -Value $oldImage", script);
        Assert.Contains("Set-ItemProperty -LiteralPath $svcKey -Name 'Start' -Value ([int]$oldStart)", script);
        // AASSvc is stopped before the change, so it has to be started again on every path.
        Assert.Contains("finally", script);
        Assert.Contains("Start-Service -Name 'AASSvc'", script);
    }

    [Fact]
    public async Task FixAcerServicesAsync_SuccessWhenRunnerReturnsZero()
    {
        SystemToolsService.ElevatedRunnerSeam = script =>
        {
            Assert.Contains("AcerCentralService.exe", script);
            Assert.Contains("AASSvc", script);
            return Task.FromResult(0);
        };

        var result = await SystemToolsService.FixAcerServicesAsync();
        Assert.True(result.Success);
        Assert.Contains("başarıyla", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FixAcerServicesAsync_PutsBothPreviousServiceImagesBackWhenTheRepairFails()
    {
        var script = await CaptureScriptAsync(() => SystemToolsService.FixAcerServicesAsync());

        Assert.Contains("$oldAgentImage", script);
        Assert.Contains("$oldLightingImage", script);
        Assert.Contains("Set-ItemProperty -LiteralPath $agentKey -Name 'ImagePath' -Value $oldAgentImage", script);
        Assert.Contains("Set-ItemProperty -LiteralPath $lightingKey -Name 'ImagePath' -Value $oldLightingImage", script);
        Assert.Contains("finally", script);
    }

    [Fact]
    public async Task RestoreMuxSwitchAsync_SetsRegistryKeyAndCleansLegacyTask()
    {
        SystemToolsService.ElevatedRunnerSeam = script =>
        {
            Assert.Contains("discrete_gpu_support", script);
            Assert.Contains("AcerNitroSenseMuxRestore", script);
            return Task.FromResult(0);
        };

        var result = await SystemToolsService.RestoreMuxSwitchAsync();
        Assert.True(result.Success);
        Assert.Contains("etkinleştirildi", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RestoreMuxSwitchAsync_RemovesOnlyTheLegacyTaskInTheRootFolder_AndOnlyWhenItRunsTheOldScript()
    {
        var script = await CaptureScriptAsync(() => SystemToolsService.RestoreMuxSwitchAsync());

        // Looked up and removed by folder and name, never by name alone: a task of the same name in another folder
        // is not the one the old scripts left behind, and this script never sees it.
        Assert.Contains(@"$taskPath = '\'", script);
        Assert.Contains("Get-ScheduledTask -TaskName $taskName -TaskPath $taskPath -ErrorAction SilentlyContinue", script);
        Assert.Contains("Unregister-ScheduledTask -TaskName $taskName -TaskPath $taskPath -Confirm:$false", script);
        Assert.DoesNotContain("Get-ScheduledTask -TaskName 'AcerNitroSenseMuxRestore'", script);
        Assert.DoesNotContain("Unregister-ScheduledTask -TaskName 'AcerNitroSenseMuxRestore'", script);

        // The action is read before anything is removed, and it has to be the old script's: one of the two script
        // names, or the command line both of them registered, which writes discrete_gpu_support.
        const string check = @"if ($actionText -notmatch 'Restore-Mux-Setting\.ps1|Fix-NitroSense-Service\.ps1|discrete_gpu_support') {";
        const string remove = "Unregister-ScheduledTask -TaskName $taskName -TaskPath $taskPath -Confirm:$false";
        var checkedAt = script.IndexOf(check, StringComparison.Ordinal);
        var removedAt = script.IndexOf(remove, StringComparison.Ordinal);
        Assert.True(checkedAt >= 0, "the action of the legacy task is not checked");
        Assert.True(removedAt >= 0, "the legacy task is not removed");
        Assert.True(checkedAt < removedAt, "the action has to be checked before the task is removed");

        // A task that is not ours stops the repair before the value is written, so a failure leaves nothing half done.
        var writtenAt = script.IndexOf("Set-ItemProperty -LiteralPath $regPath -Name 'discrete_gpu_support' -Value 1", StringComparison.Ordinal);
        Assert.True(writtenAt >= 0, "the repair no longer writes discrete_gpu_support");
        Assert.True(removedAt < writtenAt, "the legacy task is handled before the value is written");

        // A removal that fails is not swallowed, and the task is looked up again afterwards.
        Assert.DoesNotContain(remove + " -ErrorAction SilentlyContinue", script);
        Assert.Equal(2, Occurrences(script, "Get-ScheduledTask -TaskName $taskName -TaskPath $taskPath"));
    }

    [Fact]
    public async Task RestoreMuxSwitchAsync_ScriptParsesAsPowerShell()
    {
        // The script is built by string concatenation, so a snippet that reads correctly in C# can still be invalid
        // PowerShell, and the failure would only show up on a user's machine as an elevated script that exits
        // without doing anything. Parsing compiles the text without running a single command.
        if (!OperatingSystem.IsWindows()) return;

        var script = await CaptureScriptAsync(() => SystemToolsService.RestoreMuxSwitchAsync());
        string path = Path.Combine(Path.GetTempPath(), "nitrolite-parse-restore-mux-" + Guid.NewGuid().ToString("N") + ".ps1");
        File.WriteAllText(path, script, System.Text.Encoding.UTF8);
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "powershell.exe",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add(
                "$e = $null; [void][System.Management.Automation.Language.Parser]::ParseFile('" +
                path.Replace("'", "''") + "', [ref]$null, [ref]$e); " +
                "if ($e) { $e | ForEach-Object { $_.Message }; exit 1 } else { exit 0 }");

            using var process = System.Diagnostics.Process.Start(psi)!;
            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();
            Assert.True(process.WaitForExit(30000), "PowerShell did not finish");

            Assert.True(process.ExitCode == 0, "RestoreMuxSwitchAsync does not build valid PowerShell: " + stdout + stderr);
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    private static int Occurrences(string text, string part)
    {
        var count = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0;
             at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    [Fact]
    public async Task RestoreMuxSwitchAsync_RepairsAnExistingKeyInsteadOfCreatingOne()
    {
        var script = await CaptureScriptAsync(() => SystemToolsService.RestoreMuxSwitchAsync());

        // Creating the key on a machine without a MUX switch would leave a setting nothing reads behind.
        Assert.DoesNotContain("New-Item", script);
        Assert.Contains("Test-Path -LiteralPath $regPath", script);
        Assert.Contains("$old", script);
    }

    [Fact]
    public async Task OptimizePcAsync_AppliesAllDebloatAndHagsOptimizations()
    {
        SystemToolsService.ElevatedRunnerSeam = script =>
        {
            Assert.Contains("SysMain", script);
            Assert.Contains("HwSchMode", script);
            Assert.Contains("ReTrim", script);
            return Task.FromResult(0);
        };

        var result = await SystemToolsService.OptimizePcAsync();
        Assert.True(result.Success);
        Assert.Contains("başarıyla", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    // The undo record is now written by the unelevated side before the prompt (AuditG3SecurityTests covers the order
    // and the first-record-wins merge), so the elevated script no longer contains Save-Backup or reads $backupPath.

    [Fact]
    public async Task OptimizePcAsync_LeavesTheEdgeUpdaterAndTheAudioStackAlone()
    {
        var script = await CaptureScriptAsync(() => SystemToolsService.OptimizePcAsync());

        // Turning the Edge updater off would stop security updates; restarting audiodg only glitches the sound.
        Assert.DoesNotContain("edgeupdate", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("audiodg", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AudioEndpointBuilder", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AudioSrv", script, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RestoreOptimizePcAsync_RemovesTheHagsValueThatDidNotExistBefore()
    {
        await File.WriteAllTextAsync(SystemToolsService.OptimizeBackupPath, "{\"services\":{},\"hags\":-1,\"tasks\":[]}");

        var script = await CaptureScriptAsync(() => SystemToolsService.RestoreOptimizePcAsync());

        Assert.Contains("Remove-ItemProperty", script);
        Assert.Contains("HwSchMode", script);
    }

    [Fact]
    public async Task RestoreOptimizePcAsync_ReportsWhenThereIsNothingToUndo()
    {
        try { File.Delete(SystemToolsService.OptimizeBackupPath); } catch { }

        var result = await SystemToolsService.RestoreOptimizePcAsync();

        Assert.False(result.Success);
        Assert.Contains("yedeği yok", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task EveryGeneratedScriptParsesAsPowerShell()
    {
        var scripts = new List<(string Name, string Script)>
        {
            ("fix_lighting", await CaptureScriptAsync(() => SystemToolsService.FixKeyboardLightingAsync())),
            ("fix_services", await CaptureScriptAsync(() => SystemToolsService.FixAcerServicesAsync())),
            ("restore_mux", await CaptureScriptAsync(() => SystemToolsService.RestoreMuxSwitchAsync())),
            ("optimize", await CaptureScriptAsync(() => SystemToolsService.OptimizePcAsync()))
        };

        await File.WriteAllTextAsync(SystemToolsService.OptimizeBackupPath, "{\"services\":{},\"hags\":-1,\"tasks\":[]}");
        scripts.Add(("restore_optimize", await CaptureScriptAsync(() => SystemToolsService.RestoreOptimizePcAsync())));

        // R3-6: the cleaner's elevated launch script is generated text too, and it is the one that creates the folder
        // it runs the tool from. It was missing from this list, so a syntax error in it would have shipped unseen.
        scripts.Add(("clean_memory", MemoryCleanerService.BuildIsolatedLaunchScript(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NitroLite", MemoryCleanerService.ToolFileName))));

        foreach (var (name, script) in scripts)
        {
            var path = Path.Combine(_tempDir, name + ".ps1");
            await File.WriteAllTextAsync(path, script);

            var psi = new ProcessStartInfo
            {
                FileName = WindowsPaths.WindowsPowerShell,
                Arguments = $"-NoProfile -NonInteractive -Command \"$null = [ScriptBlock]::Create((Get-Content -Raw -LiteralPath '{path}'))\"",
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var p = Process.Start(psi)!;
            var stderr = await p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();
            Assert.True(p.ExitCode == 0, $"{name} is not valid PowerShell: {stderr}");
        }
    }
}
