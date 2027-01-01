using System.IO;
using NitroLite.Core;
using NitroLite.Desktop.ViewModels;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// Issue 3: the header's Update button gave no sign of life, because the progress was printed on the settings page
/// only. The install is a fake; nothing is downloaded and no process is started.
/// </summary>
public class Issue3UpdateHeaderTests
{
    private static async Task<(MainViewModel Vm, Phase3Fakes.FakeUpdates Updates)> PendingAsync()
    {
        var updates = new Phase3Fakes.FakeUpdates
        {
            IsPackaged = true,
            CheckResult = new UpdateCheckResult(
                "v9.9.9", "https://example.invalid/notes", "abc123",
                "https://example.invalid/NitroLite.zip", "NitroLite.zip", 1024)
        };
        var vm = new MainViewModel(new AppSettings(), new Phase3Fakes.StubHardware(), null,
            Path.Combine(Path.GetTempPath(), "nitrolite-i3h-" + Guid.NewGuid().ToString("N") + ".json"),
            updates: updates, urlOpener: _ => { });
        await vm.InitializeAsync();
        vm.CheckUpdatesCommand.Execute(null);
        await Phase3Fakes.WaitUntilAsync(() => vm.HasPendingUpdate);
        return (vm, updates);
    }

    [Fact]
    public async Task TheHeader_FollowsTheProgress_ShowsAFailure_AndStartsAgainFromZero()
    {
        var (vm, updates) = await PendingAsync();
        using var _ = vm;
        // Finding a version is not something the header repeats: the button already says it.
        Assert.Equal("", vm.HeaderUpdateStatus);

        var install = new TaskCompletionSource<UpdateInstallResult>();
        updates.OnInstall = progress =>
        {
            progress?.Report(0.42);
            return install.Task;
        };
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => { lock (raised) raised.Add(e.PropertyName); };

        var running = vm.UpdateNowCommand.ExecuteAsync(null);
        await Phase3Fakes.WaitUntilAsync(() => vm.UpdateProgressPercent == 42);
        Assert.Equal(Loc.T($"%{42}"), vm.UpdateProgressText);
        lock (raised)
        {
            Assert.Contains(nameof(MainViewModel.UpdateProgressPercent), raised);
            Assert.Contains(nameof(MainViewModel.UpdateProgressText), raised);
        }

        install.SetResult(UpdateInstallResult.Fail("boom"));
        await running;
        Assert.False(vm.IsUpdateInstalling);
        Assert.Equal(vm.Labels.UpdateFailed("boom"), vm.HeaderUpdateStatus);
        Assert.True(vm.HasHeaderUpdateStatus);

        var second = new TaskCompletionSource<UpdateInstallResult>();
        updates.OnInstall = _ => second.Task;
        var again = vm.UpdateNowCommand.ExecuteAsync(null);
        Assert.Equal(0, vm.UpdateProgressPercent);
        Assert.Equal("", vm.HeaderUpdateStatus);
        second.SetResult(UpdateInstallResult.Fail("again"));
        await again;
    }

    [Fact]
    public async Task TheHeader_SaysItIsRestarting()
    {
        var (vm, updates) = await PendingAsync();
        using var _ = vm;
        updates.OnInstall = _ => Task.FromResult(UpdateInstallResult.Installed("/tmp/NitroLite"));
        var atRestart = "";
        vm.RestartRequest = () =>
        {
            atRestart = vm.HeaderUpdateStatus;
            return Task.CompletedTask;
        };

        await vm.UpdateNowCommand.ExecuteAsync(null);

        Assert.Equal(vm.Labels.UpdateRestarting, atRestart);
        // The app is still here, so the header asks for the restart instead of claiming one is under way.
        Assert.Equal(vm.Labels.UpdateInstalled, vm.HeaderUpdateStatus);
    }
}
