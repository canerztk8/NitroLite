using System.ComponentModel;
using System.IO;
using System.Text;
using System.Text.Json;
using NitroLite.Core;
using NitroLite.Desktop.ViewModels;
using NitroLite.Windows;
using NitroLite.Windows.Core;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// Issue 25: NitroLite sat in a folder the signed-in user can change (a Desktop copy), the elevated sign-in entry was
/// refused, and the window then offered nothing else, because the plain Run row is hidden whenever the elevated switch
/// exists. An older build's task was also removed without a word. The plain row is the fallback now, and a removal is
/// said out loud.
/// </summary>
public class Issue25AutoStartFallbackTests
{
    private const string UserSid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
    private const string InstalledExe = @"C:\Program Files\NitroLite\NitroLite.exe";
    private const string DesktopExe = @"C:\Users\someone\Desktop\NitroLite\NitroLite.exe";

    // ---------------------------------------------------------------- fakes

    private sealed class FakeElevated : IAutoStartService
    {
        public AutoStartRefusal Preflight { get; set; }
        public bool PlainFallbackSafe { get; set; } = true;
        public int DisableCalls { get; private set; }
        public Action? OnEnable { get; set; }
        public AutoStartRefusal Refusal { get; set; }
        public AutoStartRegistration Registered { get; set; } = AutoStartRegistration.None;
        public bool Enabled { get; set; }
        public int Preflights { get; private set; }

        public Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default) => Task.FromResult(Enabled);

        public Task<bool> EnableAsync(CancellationToken cancellationToken = default)
        {
            if (Refusal != AutoStartRefusal.None) return Task.FromResult(false);
            Enabled = true;
            OnEnable?.Invoke();
            return Task.FromResult(true);
        }

        public Task<bool> DisableAsync(CancellationToken cancellationToken = default)
        {
            DisableCalls++;
            Enabled = false;
            return Task.FromResult(true);
        }

        public AutoStartRefusal LastRefusal => Refusal;

        public AutoStartRefusal PreflightLocation()
        {
            Preflights++;
            return Preflight;
        }

        public bool IsPlainFallbackSafe() => PlainFallbackSafe;

        public Task<AutoStartRegistration> ReconcileRegistrationAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Registered);
    }

    private sealed class FakeRun : IRunAtStartupService
    {
        public bool IsSupported => true;
        public bool Enabled { get; set; }
        public int Writes { get; private set; }
        public bool ReadFails { get; set; }

        public Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default) =>
            ReadFails ? Task.FromException<bool>(new IOException("registry")) : Task.FromResult(Enabled);

        public Task<bool> SetEnabledAsync(bool enabled, bool startMinimized, CancellationToken cancellationToken = default)
        {
            Writes++;
            Enabled = enabled;
            return Task.FromResult(true);
        }
    }

    private static MainViewModel Create(IAutoStartService? autoStart, IRunAtStartupService? run) =>
        new(new AppSettings(), hardware: null, platform: null,
            Path.Combine(Path.GetTempPath(), $"nitrolite_issue25_{Guid.NewGuid():N}.json"),
            autoStart: autoStart, runAtStartup: run);

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (int i = 0; i < 200 && !condition(); i++) await Task.Delay(20);
    }

    // ---------------------------------------------------------------- Fix A: the fallback row

    [Fact]
    public async Task APreflightRefusal_ShowsThePlainRowAtStartup_WithoutAClick()
    {
        var elevated = new FakeElevated { Preflight = AutoStartRefusal.UserWritableFolder };
        using var vm = Create(elevated, new FakeRun());

        Assert.False(vm.ShowRunAtStartupRow);
        await vm.InitializeAsync();

        Assert.True(vm.ShowRunAtStartupRow);
        Assert.Equal(1, elevated.Preflights);
    }

    [Fact]
    public async Task ATrustedElevatedTask_KeepsThePlainRowHidden_SoNothingStartsTwice()
    {
        var elevated = new FakeElevated { Registered = AutoStartRegistration.Trusted, Enabled = true };
        using var vm = Create(elevated, new FakeRun());

        await vm.InitializeAsync();

        Assert.True(vm.AutoStartOn);
        Assert.False(vm.ShowRunAtStartupRow);
    }

    [Fact]
    public async Task AnUntrustedTaskThatIsStillRegistered_KeepsThePlainRowHiddenUntilTheSwitchIsOff()
    {
        // The edge: not elevated, so the untrusted task could not be removed. Offering the plain entry beside it would
        // start NitroLite twice; the status line tells the user to turn the elevated switch off, and the row follows.
        var elevated = new FakeElevated
        {
            Preflight = AutoStartRefusal.UserWritableFolder,
            Registered = AutoStartRegistration.Untrusted,
            Enabled = true
        };
        using var vm = Create(elevated, new FakeRun());

        await vm.InitializeAsync();

        Assert.True(vm.AutoStartOn);
        Assert.False(vm.ShowRunAtStartupRow);
        Assert.Equal(vm.Labels.AutoStartRegistrationUntrusted, vm.AutoStartStatus);
    }

    [Fact]
    public async Task ALocationRefusalFromTheSwitch_RevealsThePlainRow_AndRaisesTheChange()
    {
        // The preflight said nothing (a service without one), so the click is what finds out.
        var elevated = new FakeElevated { Refusal = AutoStartRefusal.UserWritableFolder };
        using var vm = Create(elevated, new FakeRun());
        await vm.InitializeAsync();
        Assert.False(vm.ShowRunAtStartupRow);

        var raised = new List<string?>();
        ((INotifyPropertyChanged)vm).PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.AutoStartOn = true;
        await WaitForAsync(() => vm.AutoStartStatus == vm.Labels.AutoStartRefusedUserWritableFolder);

        Assert.Equal(vm.Labels.AutoStartRefusedUserWritableFolder, vm.AutoStartStatus);
        Assert.False(vm.AutoStartOn);
        Assert.True(vm.ShowRunAtStartupRow);
        Assert.Contains(nameof(MainViewModel.ShowRunAtStartupRow), raised);
    }

    [Theory]
    [InlineData(AutoStartRefusal.UserWritableFolder, true, true)]
    [InlineData(AutoStartRefusal.DownloadOrTempFolder, true, true)]
    [InlineData(AutoStartRefusal.DownloadOrTempFolder, false, false)]
    [InlineData(AutoStartRefusal.WritableFolder, false, false)]
    [InlineData(AutoStartRefusal.UserWritableFolder, false, false)]
    public async Task ThePlainRowIsOfferedAtStartup_OnlyWhereNoOtherAccountCanChangeTheFile(
        AutoStartRefusal refusal, bool safe, bool visible)
    {
        // A Run entry runs whatever is at the path as this user at every sign-in: a folder another account can write to
        // (C:\WinTools, C:\Windows\Temp) would be a way from that account to this one.
        var elevated = new FakeElevated { Preflight = refusal, PlainFallbackSafe = safe };
        using var vm = Create(elevated, new FakeRun());

        await vm.InitializeAsync();

        Assert.Equal(visible, vm.ShowRunAtStartupRow);
    }

    [Theory]
    [InlineData(AutoStartRefusal.UserWritableFolder, true, true)]
    [InlineData(AutoStartRefusal.DownloadOrTempFolder, false, false)]
    [InlineData(AutoStartRefusal.WritableFolder, false, false)]
    [InlineData(AutoStartRefusal.WritableFolder, true, true)]
    public async Task ALocationRefusalFromTheClick_RevealsThePlainRow_OnlyWhenItIsSafe(
        AutoStartRefusal refusal, bool safe, bool visible)
    {
        var elevated = new FakeElevated { Refusal = refusal, PlainFallbackSafe = safe };
        using var vm = Create(elevated, new FakeRun());
        await vm.InitializeAsync();

        vm.AutoStartOn = true;
        await WaitForAsync(() => !string.IsNullOrEmpty(vm.AutoStartStatus));
        await Task.Delay(50);

        Assert.Equal(visible, vm.ShowRunAtStartupRow);
    }

    [Fact]
    public async Task AFailureThatIsNotAboutTheLocation_DoesNotRevealThePlainRow()
    {
        // Enable fails without a refusal reason: a declined UAC prompt, for example.
        var failing = new FailingElevated();
        using var vm = Create(failing, new FakeRun());
        await vm.InitializeAsync();

        vm.AutoStartOn = true;
        await WaitForAsync(() => vm.AutoStartStatus == vm.Labels.AutoStartFailed);

        Assert.Equal(vm.Labels.AutoStartFailed, vm.AutoStartStatus);
        Assert.False(vm.ShowRunAtStartupRow);
    }

    private sealed class FailingElevated : IAutoStartService
    {
        public Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> EnableAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> DisableAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    [Fact]
    public async Task APlainEntryThatExists_IsAlwaysVisible_SoItCanBeTurnedOff()
    {
        var elevated = new FakeElevated { Registered = AutoStartRegistration.Trusted, Enabled = true };
        using var vm = Create(elevated, new FakeRun { Enabled = true });

        await vm.InitializeAsync();

        Assert.True(vm.RunAtStartupOn);
        Assert.True(vm.ShowRunAtStartupRow);
    }

    [Fact]
    public async Task TurningThePlainEntryOnFromTheFallback_WritesItAndStaysVisible()
    {
        var elevated = new FakeElevated { Preflight = AutoStartRefusal.WritableFolder };
        var run = new FakeRun();
        using var vm = Create(elevated, run);
        await vm.InitializeAsync();

        vm.RunAtStartupOn = true;
        await WaitForAsync(() => run.Writes > 0);

        Assert.True(run.Enabled);
        Assert.True(vm.ShowRunAtStartupRow);
        // Refreshing the state must not have written anything of its own.
        Assert.Equal(1, run.Writes);
    }

    [Fact]
    public async Task WithoutAnElevatedService_TheRowFollowsTheRunSupport()
    {
        using var linux = Create(autoStart: null, new FakeRun());
        await linux.InitializeAsync();
        Assert.False(linux.AutoStartAvailable);
        Assert.True(linux.ShowRunAtStartupRow);

        using var nothing = Create(autoStart: null, run: null);
        await nothing.InitializeAsync();
        Assert.False(nothing.ShowRunAtStartupRow);
    }

    [Fact]
    public async Task TurningThePlainEntryOn_WithNoTaskRegistered_AsksForNoPromptToRemoveOne()
    {
        // DisableAsync on the real service runs schtasks /Delete elevated: a UAC prompt for a task that is not there.
        var elevated = new FakeElevated { Preflight = AutoStartRefusal.UserWritableFolder, Enabled = false };
        var run = new FakeRun();
        using var vm = Create(elevated, run);
        await vm.InitializeAsync();

        vm.RunAtStartupOn = true;
        await WaitForAsync(() => run.Writes > 0);
        await Task.Delay(50);

        Assert.True(run.Enabled);
        Assert.Equal(0, elevated.DisableCalls);
    }

    [Fact]
    public async Task TurningThePlainEntryOn_WithATaskRegistered_RemovesIt()
    {
        var elevated = new FakeElevated { Registered = AutoStartRegistration.Untrusted, Enabled = true };
        var run = new FakeRun();
        using var vm = Create(elevated, run);
        await vm.InitializeAsync();

        vm.RunAtStartupOn = true;
        await WaitForAsync(() => elevated.DisableCalls > 0);

        Assert.Equal(1, elevated.DisableCalls);
    }

    [Fact]
    public async Task TurningTheElevatedEntryOn_DoesNotRewriteThePlainEntryOrRemoveTheFreshTask()
    {
        // StartMinimizedOn is switched on by the elevated switch, and its setter re-writes a plain entry that exists.
        // That re-write would run beside the elevated enable and end by deleting the task just created.
        var run = new FakeRun { Enabled = true };
        var elevated = new FakeElevated { Registered = AutoStartRegistration.Trusted };
        elevated.OnEnable = () => run.Enabled = false; // the real service removes the Run entry on success
        using var vm = Create(elevated, run);
        await vm.InitializeAsync();
        Assert.True(vm.RunAtStartupOn);
        Assert.False(vm.StartMinimizedOn);

        vm.AutoStartOn = true;
        await WaitForAsync(() => !vm.RunAtStartupOn);
        await Task.Delay(50);

        Assert.True(vm.StartMinimizedOn);
        Assert.Equal(0, run.Writes);
        Assert.Equal(0, elevated.DisableCalls);
        Assert.True(elevated.Enabled);
        Assert.True(vm.AutoStartOn);
        // The Run entry the elevated enable removed is no longer shown as on.
        Assert.False(vm.RunAtStartupOn);
    }

    [Fact]
    public async Task TurningTheElevatedSwitchOff_RaisesTheRowChange_AndRevealsTheFallback()
    {
        var elevated = new FakeElevated
        {
            Preflight = AutoStartRefusal.UserWritableFolder,
            Registered = AutoStartRegistration.Untrusted,
            Enabled = true
        };
        using var vm = Create(elevated, new FakeRun());
        await vm.InitializeAsync();
        Assert.False(vm.ShowRunAtStartupRow);

        var raised = new List<string?>();
        ((INotifyPropertyChanged)vm).PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.AutoStartOn = false;

        Assert.Contains(nameof(MainViewModel.ShowRunAtStartupRow), raised);
        await WaitForAsync(() => !elevated.Enabled);
        Assert.True(vm.ShowRunAtStartupRow);
    }

    [Fact]
    public async Task TurningThePlainEntryOnOrOff_RaisesTheRowChange()
    {
        var elevated = new FakeElevated { Preflight = AutoStartRefusal.UserWritableFolder };
        using var vm = Create(elevated, new FakeRun());
        await vm.InitializeAsync();

        var raised = new List<string?>();
        ((INotifyPropertyChanged)vm).PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.RunAtStartupOn = true;

        // Raised by the setter itself, before the write has had a chance to finish.
        Assert.Contains(nameof(MainViewModel.ShowRunAtStartupRow), raised);
    }

    // ---------------------------------------------------------------- Fix B: the removal is said out loud

    [Fact]
    public async Task ARemovedUntrustedTask_IsReportedOnTheSettingsPage_AndOffersThePlainRow()
    {
        var elevated = new FakeElevated
        {
            Registered = AutoStartRegistration.Removed,
            Enabled = false,
            Preflight = AutoStartRefusal.UserWritableFolder
        };
        using var vm = Create(elevated, new FakeRun());

        await vm.InitializeAsync();

        Assert.False(vm.AutoStartOn);
        Assert.Equal(vm.Labels.AutoStartRegistrationRemoved, vm.AutoStartStatus);
        Assert.True(vm.HasAutoStartStatus);
        Assert.True(vm.ShowRunAtStartupRow);
    }

    [Fact]
    public async Task ARemovedTask_DoesNotByItselfOfferThePlainRow()
    {
        // The task may have pointed at an old Desktop copy while this install, in Program Files, is fine: the removal
        // is a status line, and only this install's own location decides the row.
        var elevated = new FakeElevated { Registered = AutoStartRegistration.Removed, Enabled = false };
        using var vm = Create(elevated, new FakeRun());

        await vm.InitializeAsync();

        Assert.Equal(vm.Labels.AutoStartRegistrationRemoved, vm.AutoStartStatus);
        Assert.False(vm.ShowRunAtStartupRow);
    }

    [Fact]
    public async Task NoRemoval_NoRemovalNotice()
    {
        var elevated = new FakeElevated { Registered = AutoStartRegistration.None, Enabled = false };
        using var vm = Create(elevated, new FakeRun());

        await vm.InitializeAsync();

        Assert.True(string.IsNullOrEmpty(vm.AutoStartStatus));
        Assert.False(vm.ShowRunAtStartupRow);
    }

    // ---------------------------------------------------------------- "start in the tray" on its own starts nothing

    [Fact]
    public async Task StartInTrayAlone_SaysThatNothingStartsAtSignIn_UntilOneOfTheSwitchesIsOn()
    {
        var run = new FakeRun();
        using var vm = Create(new FakeElevated(), run);
        await vm.InitializeAsync();
        Assert.False(vm.ShowStartupNotRegisteredHint);

        var raised = new List<string?>();
        ((INotifyPropertyChanged)vm).PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.StartMinimizedOn = true;
        Assert.True(vm.ShowStartupNotRegisteredHint);
        Assert.Contains(nameof(MainViewModel.ShowStartupNotRegisteredHint), raised);

        raised.Clear();
        vm.AutoStartOn = true;
        Assert.False(vm.ShowStartupNotRegisteredHint);
        Assert.Contains(nameof(MainViewModel.ShowStartupNotRegisteredHint), raised);

        raised.Clear();
        vm.AutoStartOn = false;
        Assert.True(vm.ShowStartupNotRegisteredHint);
        Assert.Contains(nameof(MainViewModel.ShowStartupNotRegisteredHint), raised);

        raised.Clear();
        vm.RunAtStartupOn = true;
        Assert.False(vm.ShowStartupNotRegisteredHint);
        Assert.Contains(nameof(MainViewModel.ShowStartupNotRegisteredHint), raised);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ARegistrationFoundAtStartup_KeepsTheHintHidden(bool task, bool plain)
    {
        var elevated = new FakeElevated
        {
            Registered = task ? AutoStartRegistration.Trusted : AutoStartRegistration.None,
            Enabled = task
        };
        using var vm = Create(elevated, new FakeRun { Enabled = plain });
        vm.StartMinimizedOn = true;

        // Not read yet: the hint must not claim anything about a registration nobody has looked at.
        Assert.False(vm.ShowStartupNotRegisteredHint);

        // What a bound view would be left showing: the value at the last notification.
        bool shown = false;
        ((INotifyPropertyChanged)vm).PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.ShowStartupNotRegisteredHint))
                shown = vm.ShowStartupNotRegisteredHint;
        };

        await vm.InitializeAsync();

        Assert.False(vm.ShowStartupNotRegisteredHint);
        Assert.False(shown);
    }

    [Fact]
    public async Task AStoredTrayPreference_WithNothingRegistered_IsSaidOnceTheStateIsRead()
    {
        using var vm = Create(new FakeElevated(), new FakeRun());
        vm.StartMinimizedOn = true;
        bool shown = false;
        ((INotifyPropertyChanged)vm).PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.ShowStartupNotRegisteredHint))
                shown = vm.ShowStartupNotRegisteredHint;
        };

        await vm.InitializeAsync();

        Assert.True(shown);
    }

    [Fact]
    public async Task AStateThatCouldNotBeRead_IsNotReportedAsNotStarting()
    {
        using var vm = Create(new FakeElevated(), new FakeRun { ReadFails = true });
        vm.StartMinimizedOn = true;

        await vm.InitializeAsync();

        Assert.False(vm.ShowStartupNotRegisteredHint);
    }

    [Fact]
    public async Task WithNoWayToStartWithTheSession_ThereIsNoHint()
    {
        using var vm = Create(autoStart: null, run: null);
        await vm.InitializeAsync();

        vm.StartMinimizedOn = true;

        Assert.False(vm.ShowStartupNotRegisteredHint);
    }

    // ---------------------------------------------------------------- the refusal texts

    [Fact]
    public void OnlyTheUserWritableRefusal_PointsAtThePlainOption_TheOthersPointAtProgramFiles()
    {
        using var vm = Create(new FakeElevated(), new FakeRun());
        var labels = vm.Labels;

        var user = labels.AutoStartRefusedUserWritableFolder;
        Assert.Contains(labels.RunAtStartup, user, StringComparison.Ordinal);
        Assert.Contains("yukarıdaki", user, StringComparison.Ordinal);
        Assert.DoesNotContain("aşağıdaki", user, StringComparison.Ordinal);
        Assert.Contains("yönetici onayı", user, StringComparison.Ordinal);
        Assert.Contains("Program Files", user, StringComparison.Ordinal);
        Assert.DoesNotContain("O zamana kadar", user, StringComparison.Ordinal);

        foreach (var text in new[] { labels.AutoStartRefusedDownloadFolder, labels.AutoStartRefusedWritableFolder })
        {
            Assert.Contains("Program Files", text, StringComparison.Ordinal);
            Assert.DoesNotContain(labels.RunAtStartup, text, StringComparison.Ordinal);
            Assert.DoesNotContain("yönetici onayı", text, StringComparison.Ordinal);
        }

        Assert.Contains("Program Files", labels.AutoStartRegistrationRemoved, StringComparison.Ordinal);
        Assert.DoesNotContain("aşağıdaki", labels.AutoStartRegistrationRemoved, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryNewOrChangedLabel_IsTranslatedInEveryLanguage()
    {
        using var vm = Create(new FakeElevated(), new FakeRun());
        var labels = vm.Labels;
        var keys = new[]
        {
            labels.AutoStartRefusedDownloadFolder,
            labels.AutoStartRefusedWritableFolder,
            labels.AutoStartRefusedUserWritableFolder,
            labels.AutoStartRegistrationRemoved,
            labels.StartupNotRegisteredHint
        };

        string langDir = Path.Combine(RepoRoot(), "NitroLite.Core", "Lang");
        var files = Directory.GetFiles(langDir, "*.json");
        Assert.Equal(9, files.Length);

        foreach (var file in files)
        {
            var map = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file, Encoding.UTF8))!;
            foreach (var key in keys)
            {
                Assert.True(map.TryGetValue(key, out var value), $"{Path.GetFileName(file)} lacks: {key}");
                Assert.False(string.IsNullOrWhiteSpace(value));
                Assert.NotEqual(key, value);
            }

            // The retired wording must not linger as a dead key.
            Assert.DoesNotContain(map.Keys, k => k.Contains("O zamana kadar NitroLite her açılışta yönetici onayı ister", StringComparison.Ordinal));
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NitroLite.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    // ---------------------------------------------------------------- the Windows adapter and service

    private sealed class TaskStore : IProcessRunner
    {
        private readonly string? _xml;
        private readonly bool _deleteSucceeds;

        public TaskStore(string? xml, bool deleteSucceeds = true)
        {
            _xml = xml;
            _deleteSucceeds = deleteSucceeds;
        }

        public List<(string Arguments, bool Elevate)> Calls { get; } = new();

        public Task<ProcessRunResult> RunAsync(
            string fileName, string arguments, bool elevate, CancellationToken cancellationToken = default)
        {
            Calls.Add((arguments, elevate));

            if (arguments.Contains("/XML", StringComparison.Ordinal))
            {
                return Task.FromResult(_xml == null
                    ? new ProcessRunResult(1, "", "ERROR: Access is denied.", Started: true)
                    : new ProcessRunResult(0, _xml, "", Started: true));
            }

            if (arguments.StartsWith("/Delete", StringComparison.Ordinal) && !_deleteSucceeds)
            {
                return Task.FromResult(new ProcessRunResult(1, "", "ERROR: Access is denied.", Started: true));
            }

            // Registered as far as every other query and the deletion are concerned.
            return Task.FromResult(new ProcessRunResult(0, "", "", Started: true));
        }
    }

    private static string TaskXml(string command) => ElevatedStartupService.BuildTaskXml(command, "--autostart", UserSid);

    private static ElevatedAutoStartService Adapter(
        TaskStore runner, bool elevated, string taskTarget, AutoStartRefusal location)
    {
        var core = new ElevatedStartupService(
            runner, isElevated: () => elevated, executablePath: () => InstalledExe, userId: () => UserSid,
            registerTask: (_, _, _, _) => null, checkLocation: _ => location);
        return new ElevatedAutoStartService(core, repairLegacyRunEntry: () => true);
    }

    [Fact]
    public async Task Reconcile_ReportsRemoved_WhenAnElevatedProcessDeletesAnUntrustedTask()
    {
        var runner = new TaskStore(TaskXml(DesktopExe));
        var adapter = Adapter(runner, elevated: true, DesktopExe, AutoStartRefusal.UserWritableFolder);

        Assert.Equal(AutoStartRegistration.Removed, await adapter.ReconcileRegistrationAsync());
        Assert.Contains(runner.Calls, c => c.Arguments.StartsWith("/Delete", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reconcile_ReportsUntrusted_WhenTheDeletionFails()
    {
        var runner = new TaskStore(TaskXml(DesktopExe), deleteSucceeds: false);
        var adapter = Adapter(runner, elevated: true, DesktopExe, AutoStartRefusal.UserWritableFolder);

        Assert.Equal(AutoStartRegistration.Untrusted, await adapter.ReconcileRegistrationAsync());
    }

    [Fact]
    public async Task Reconcile_ReportsUntrusted_WhenNotElevated_AndDeletesNothing()
    {
        var runner = new TaskStore(TaskXml(DesktopExe));
        var adapter = Adapter(runner, elevated: false, DesktopExe, AutoStartRefusal.UserWritableFolder);

        Assert.Equal(AutoStartRegistration.Untrusted, await adapter.ReconcileRegistrationAsync());
        Assert.DoesNotContain(runner.Calls, c => c.Arguments.StartsWith("/Delete", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reconcile_TrustedStaysTrusted_AndNothingIsReportedRemoved()
    {
        var runner = new TaskStore(TaskXml(InstalledExe));
        var adapter = Adapter(runner, elevated: true, InstalledExe, AutoStartRefusal.None);

        Assert.Equal(AutoStartRegistration.Trusted, await adapter.ReconcileRegistrationAsync());
        Assert.DoesNotContain(runner.Calls, c => c.Arguments.StartsWith("/Delete", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reconcile_WithNoTask_StaysNone()
    {
        var runner = new NothingRegistered();
        var core = new ElevatedStartupService(
            runner, isElevated: () => true, executablePath: () => InstalledExe, userId: () => UserSid,
            registerTask: (_, _, _, _) => null, checkLocation: _ => AutoStartRefusal.UserWritableFolder);
        var adapter = new ElevatedAutoStartService(core, repairLegacyRunEntry: () => true);

        Assert.Equal(AutoStartRegistration.None, await adapter.ReconcileRegistrationAsync());
    }

    private sealed class NothingRegistered : IProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(
            string fileName, string arguments, bool elevate, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProcessRunResult(1, "", "ERROR: The system cannot find the file specified.", Started: true));
    }

    [Fact]
    public void Adapter_ForwardsThePreflightToTheService()
    {
        var core = new ElevatedStartupService(
            new TaskStore(null), isElevated: () => false, executablePath: () => DesktopExe, userId: () => UserSid,
            registerTask: (_, _, _, _) => null, checkLocation: _ => AutoStartRefusal.UserWritableFolder);
        IAutoStartService adapter = new ElevatedAutoStartService(core, repairLegacyRunEntry: () => true);

        Assert.Equal(AutoStartRefusal.UserWritableFolder, adapter.PreflightLocation());
    }

    [Fact]
    public void TheDefaultFallbackAnswer_IsNo()
    {
        Assert.False(((IAutoStartService)new FailingElevated()).IsPlainFallbackSafe());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheServiceAnswersTheFallbackFromTheTrustPredicate_AndTheAdapterForwardsIt(bool trusted)
    {
        string? judged = null;
        var runner = new TaskStore(null);
        var core = new ElevatedStartupService(
            runner, isElevated: () => true, executablePath: () => DesktopExe, userId: () => UserSid,
            registerTask: (_, _, _, _) => null, checkLocation: _ => AutoStartRefusal.UserWritableFolder,
            plainFallbackTrusted: path => { judged = path; return trusted; });
        IAutoStartService adapter = new ElevatedAutoStartService(core, repairLegacyRunEntry: () => true);

        Assert.Equal(trusted, core.IsPlainFallbackSafe());
        Assert.Equal(trusted, adapter.IsPlainFallbackSafe());
        Assert.Equal(DesktopExe, judged);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public void TheFallbackIsNotSafe_WhenTheExecutablePathIsUnknown()
    {
        var core = new ElevatedStartupService(
            new TaskStore(null), isElevated: () => true, executablePath: () => null, userId: () => UserSid,
            registerTask: (_, _, _, _) => null, plainFallbackTrusted: _ => true);

        Assert.False(core.IsPlainFallbackSafe());
    }

    [Fact]
    public void TheDefaultPreflight_RefusesNothing()
    {
        IAutoStartService none = new FailingElevated();

        Assert.Equal(AutoStartRefusal.None, none.PreflightLocation());
    }

    public static IEnumerable<object[]> ServiceCases()
    {
        string downloads = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "NitroLite", "NitroLite.exe");
        string temp = Path.Combine(Path.GetTempPath(), "NitroLite", "NitroLite.exe");

        yield return new object[] { downloads, AutoStartRefusal.None, AutoStartRefusal.DownloadOrTempFolder };
        yield return new object[] { temp, AutoStartRefusal.None, AutoStartRefusal.DownloadOrTempFolder };
        yield return new object[] { InstalledExe, AutoStartRefusal.UserWritableFolder, AutoStartRefusal.UserWritableFolder };
        yield return new object[] { InstalledExe, AutoStartRefusal.WritableFolder, AutoStartRefusal.WritableFolder };
        yield return new object[] { InstalledExe, AutoStartRefusal.None, AutoStartRefusal.None };
    }

    [Theory]
    [MemberData(nameof(ServiceCases))]
    public async Task ThePreflight_AnswersWhatEnableAnswers_AndChangesNothing(
        string exe, AutoStartRefusal injected, AutoStartRefusal expected)
    {
        var runner = new TaskStore(null);
        int registered = 0;
        var service = new ElevatedStartupService(
            runner, isElevated: () => true, executablePath: () => exe, userId: () => UserSid,
            registerTask: (_, _, _, _) => { registered++; return "stop here"; }, checkLocation: _ => injected);

        var preflight = service.PreflightLocation();

        Assert.Equal(expected, preflight);
        Assert.Equal(0, registered);
        Assert.Empty(runner.Calls);
        Assert.Equal(AutoStartRefusal.None, service.LastRefusal);

        // The one source of truth: the real enable path reaches the same verdict (or, when nothing is refused, goes on
        // to register, which this script stops).
        var result = await service.EnableAsync(startMinimized: false);
        if (expected == AutoStartRefusal.None)
        {
            Assert.Equal(1, registered);
        }
        else
        {
            Assert.Equal(0, registered);
            Assert.Equal(ElevatedStartupOutcome.Failed, result.Outcome);
            Assert.Equal(expected, service.LastRefusal);
        }
    }

    [Fact]
    public void ThePreflight_WithAnUnknownExecutablePath_RefusesNothingAndChangesNothing()
    {
        var runner = new TaskStore(null);
        var service = new ElevatedStartupService(
            runner, isElevated: () => true, executablePath: () => null, userId: () => UserSid,
            registerTask: (_, _, _, _) => null, checkLocation: _ => AutoStartRefusal.UserWritableFolder);

        Assert.Equal(AutoStartRefusal.None, service.PreflightLocation());
        Assert.Empty(runner.Calls);
    }
}
