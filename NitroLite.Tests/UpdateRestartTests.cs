using System;
using System.IO;
using System.Threading.Tasks;
using NitroLite.Core;
using NitroLite.Desktop.ViewModels;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// A successful in-app update asks the shell to restart; nothing else does, and a restart that does not happen leaves
/// the card asking the user to do it.
/// </summary>
/// <remarks>The restart is the view model's delegate, so no process is started here.</remarks>
public class UpdateRestartTests
{
    private static async Task WithPendingUpdateAsync(
        UpdateInstallResult? installResult, Func<MainViewModel, Phase3Fakes.FakeUpdates, Task> body)
    {
        var path = Path.Combine(Path.GetTempPath(), $"nitrolite_update_restart_{Guid.NewGuid():N}.json");
        var updates = new Phase3Fakes.FakeUpdates
        {
            IsPackaged = true,
            ReportsProgress = false,
            CheckResult = new UpdateCheckResult(
                "v9.9.9", "https://example.invalid/notes", "abc123",
                "https://example.invalid/NitroLite.zip", "NitroLite.zip", 1024),
            InstallResult = installResult
        };

        try
        {
            using var vm = new MainViewModel(new AppSettings(), new Phase3Fakes.StubHardware(), null, path,
                updates: updates, urlOpener: _ => { });

            await vm.InitializeAsync();
            vm.CheckUpdatesCommand.Execute(null);
            await Phase3Fakes.WaitUntilAsync(() => vm.HasPendingUpdate);

            await body(vm, updates);
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    private static UpdateInstallResult Installed() => UpdateInstallResult.Installed("/tmp/NitroLite");

    [Fact]
    public async Task ASuccessfulInstall_AsksForOneRestart_AfterTheInstallHasBeenWoundUp()
    {
        await WithPendingUpdateAsync(Installed(), async (vm, _) =>
        {
            var calls = 0;
            var installingAtRequest = true;
            var cancellableAtRequest = true;
            var statusAtRequest = "";
            vm.RestartRequest = () =>
            {
                calls++;
                installingAtRequest = vm.IsUpdateInstalling;
                cancellableAtRequest = vm.CancelUpdateCommand.CanExecute(null);
                statusAtRequest = vm.UpdateStatus;
                return Task.CompletedTask;
            };

            await vm.UpdateNowCommand.ExecuteAsync(null);

            Assert.Equal(1, calls);
            Assert.False(installingAtRequest);
            Assert.False(cancellableAtRequest);
            Assert.Equal(vm.Labels.UpdateRestarting, statusAtRequest);
        });
    }

    [Fact]
    public async Task WhileTheRestartIsUnderWay_TheUpdateCannotBeStartedAgain()
    {
        await WithPendingUpdateAsync(Installed(), async (vm, updates) =>
        {
            var handover = new TaskCompletionSource();
            vm.RestartRequest = () => handover.Task;

            var running = vm.UpdateNowCommand.ExecuteAsync(null);

            Assert.False(running.IsCompleted);
            Assert.False(vm.UpdateNowCommand.CanExecute(null));
            await vm.UpdateNowCommand.ExecuteAsync(null);
            Assert.Equal(1, updates.InstallAttempts);

            handover.SetResult();
            await running;
        });
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("cancelled")]
    [InlineData("unpackaged")]
    [InlineData("throws")]
    [InlineData("no digest")]
    public async Task AnInstallThatDidNotHappen_NeverAsksForARestart(string outcome)
    {
        var result = outcome switch
        {
            "failed" => UpdateInstallResult.Fail("no"),
            "cancelled" => UpdateInstallResult.CancelledByUser(),
            _ => Installed()
        };

        await WithPendingUpdateAsync(result, async (vm, updates) =>
        {
            if (outcome == "unpackaged") updates.IsPackaged = false;
            if (outcome == "throws") updates.InstallError = new IOException("disk full");
            if (outcome == "no digest")
            {
                updates.CheckResult = updates.CheckResult! with { Sha256 = null };
                await vm.CheckUpdatesCommand.ExecuteAsync(null);
            }

            var calls = 0;
            vm.RestartRequest = () =>
            {
                calls++;
                return Task.CompletedTask;
            };

            await vm.UpdateNowCommand.ExecuteAsync(null);

            Assert.Equal(0, calls);
        });
    }

    [Fact]
    public async Task WithoutARestartHook_TheCardAsksTheUserToRestart()
    {
        await WithPendingUpdateAsync(Installed(), async (vm, _) =>
        {
            Assert.Null(vm.RestartRequest);

            await vm.UpdateNowCommand.ExecuteAsync(null);

            Assert.Equal(vm.Labels.UpdateInstalled, vm.UpdateStatus);
        });
    }

    [Theory]
    [InlineData("throws")]
    [InlineData("faults")]
    [InlineData("returns")]
    public async Task ARestartThatLeavesTheAppOpen_GoesBackToAskingTheUser(string behaviour)
    {
        await WithPendingUpdateAsync(Installed(), async (vm, _) =>
        {
            var calls = 0;
            vm.RestartRequest = () =>
            {
                calls++;
                return behaviour switch
                {
                    "throws" => throw new InvalidOperationException("no process path"),
                    "faults" => Task.FromException(new InvalidOperationException("no process path")),
                    _ => Task.CompletedTask
                };
            };

            await vm.UpdateNowCommand.ExecuteAsync(null);

            Assert.Equal(1, calls);
            Assert.Equal(vm.Labels.UpdateInstalled, vm.UpdateStatus);
        });
    }
}
