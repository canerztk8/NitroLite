using System.IO;
using System.Security.AccessControl;
using NitroLite.Core;
using NitroLite.Desktop.ViewModels;
using NitroLite.Windows;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The offer to install into Program Files, made to a copy that is refused the elevated autostart because of where it
/// sits. Every Windows step is scripted: nothing here writes to Program Files, the task store, the registry or the
/// desktop, or raises a prompt.
/// </summary>
public class ProgramFilesInstallTests
{
    private const string UserSid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
    private const string SourceExe = @"C:\Users\someone\Desktop\NitroLite\NitroLite.exe";
    private const string Target = @"C:\Program Files\NitroLite";
    private const string TargetExe = Target + @"\NitroLite.exe";
    private const string Arguments = "--install-program-files --user-sid " + UserSid;

    // ---------------------------------------------------------------- the installer

    private sealed class Runner : IProcessRunner
    {
        public ProcessRunResult Result { get; set; } = new(ProgramFilesInstaller.ExitInstalled, "", "", Started: true);
        public List<(string File, string Arguments, bool Elevate)> Calls { get; } = new();

        public Task<ProcessRunResult> RunAsync(
            string fileName, string arguments, bool elevate, CancellationToken cancellationToken = default)
        {
            Calls.Add((fileName, arguments, elevate));
            return Task.FromResult(Result);
        }
    }

    private sealed class Machine
    {
        public Runner Runner { get; } = new();
        public bool Elevated = true;
        public string Exe = SourceExe;
        public string? Sid = UserSid;
        public bool Packaged = true;
        public bool SourceTrusted = true;
        public HashSet<string> Folders { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Reparse { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Writable { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Version? TargetVersion;
        public Version? SourceVersion = new(1, 4, 23, 0);
        public AutoStartRefusal CopiedLocation = AutoStartRefusal.None;
        public bool CopyThrows;
        public string? TaskError;
        public bool ShortcutThrows;
        public List<(string Source, string Target)> Copies { get; } = new();
        public List<(string Exe, string Arguments, string Sid)> Tasks { get; } = new();
        public List<(string Path, string Target)> Shortcuts { get; } = new();
        public int RunRemovals;
        public List<string> TrustedFor { get; } = new();

        public ProgramFilesInstaller Build() => new(
            Runner,
            isElevated: () => Elevated,
            executablePath: () => Exe,
            userId: () => Sid,
            targetDirectory: () => Target,
            isPackaged: () => Packaged,
            executableTrusted: (_, sid) =>
            {
                TrustedFor.Add(sid);
                return SourceTrusted;
            },
            directoryExists: Folders.Contains,
            isReparsePoint: Reparse.Contains,
            directoryAdminOnly: folder => !Writable.Contains(folder),
            fileVersion: path => path == TargetExe ? TargetVersion : SourceVersion,
            copy: (source, target) =>
            {
                if (CopyThrows) throw new IOException("disk full");
                Copies.Add((source, target));
            },
            checkLocation: _ => CopiedLocation,
            taskService: (exe, sid) => new ElevatedStartupService(
                new Runner { Result = new ProcessRunResult(1, "", "refused", Started: true) },
                isElevated: () => true,
                executablePath: () => exe,
                userId: () => sid,
                tempFilePath: () => Path.Combine(Path.GetTempPath(), $"nitrolite_pf_{Guid.NewGuid():N}.xml"),
                registerTask: (_, path, arguments, user) =>
                {
                    Tasks.Add((path, arguments, user));
                    return TaskError;
                },
                checkLocation: _ => AutoStartRefusal.None),
            removeRunEntry: () => { RunRemovals++; return true; },
            desktopDirectory: () => @"C:\Users\someone\Desktop",
            createShortcut: (path, target) =>
            {
                if (ShortcutThrows) throw new InvalidOperationException("no shell");
                Shortcuts.Add((path, target));
            });
    }

    [Fact]
    public void CanInstall_ForThePackagedCopyInTheUsersFolder() => Assert.True(new Machine().Build().CanInstall);

    [Theory]
    [InlineData("unpackaged")]
    [InlineData("development name")]
    [InlineData("another account can write")]
    [InlineData("already installed")]
    [InlineData("no sid")]
    [InlineData("not an account sid")]
    public void CanInstall_IsFalse(string why)
    {
        var machine = new Machine();
        switch (why)
        {
            case "unpackaged": machine.Packaged = false; break;
            case "development name": machine.Exe = @"C:\dev\NitroLite.Desktop.exe"; break;
            case "another account can write": machine.SourceTrusted = false; break;
            case "already installed": machine.Exe = TargetExe.ToUpperInvariant().Replace("NITROLITE.EXE", "NitroLite.exe"); break;
            case "no sid": machine.Sid = null; break;
            case "not an account sid": machine.Sid = "S-1-5-18"; break;
        }

        Assert.False(machine.Build().CanInstall);
    }

    [Fact]
    public void ElevatedStep_CopiesAndRegistersTheInstalledExeForTheGivenUser()
    {
        var machine = new Machine { Sid = "S-1-5-21-9-9-9-500" };

        Assert.Equal(ProgramFilesInstaller.ExitInstalled, machine.Build().RunElevatedStep(UserSid));

        Assert.Equal((Path.GetDirectoryName(SourceExe)!, Target), Assert.Single(machine.Copies));
        Assert.Equal((TargetExe, "--autostart --minimized", UserSid), Assert.Single(machine.Tasks));
        Assert.Equal(0, machine.RunRemovals);
        Assert.Empty(machine.Shortcuts);
    }

    [Fact]
    public void ElevatedStep_ApprovedByAnotherAdministrator_JudgesTheSourceForTheRequestingUser()
    {
        // The token is the administrator's; the folder the package sits in belongs to the user who asked.
        var machine = new Machine { Sid = "S-1-5-21-9-9-9-500" };

        Assert.Equal(ProgramFilesInstaller.ExitInstalled, machine.Build().RunElevatedStep(UserSid));

        Assert.Equal(UserSid, Assert.Single(machine.TrustedFor));
    }

    [Fact]
    public void SourceTrust_AllowsTheNamedUser_AndNobodyElse()
    {
        var acls = new Acls();
        acls.Entries[SourceExe] = new AccessSnapshot(UserSid,
            new[] { new AccessGrant(UserSid, FileSystemRights.FullControl, Allow: true, InheritOnly: false) });

        Assert.True(DirectoryTrust.IsExecutableTrustedFor(SourceExe, UserSid, acls));
        Assert.False(DirectoryTrust.IsExecutableTrustedFor(SourceExe, "S-1-5-21-9-9-9-500", acls));
    }

    [Fact]
    public void ElevatedStep_RefusesWithoutAnAdministratorToken()
    {
        var machine = new Machine { Elevated = false };

        Assert.Equal(ProgramFilesInstaller.ExitNotElevated, machine.Build().RunElevatedStep(UserSid));

        Assert.Empty(machine.Copies);
        Assert.Empty(machine.Tasks);
    }

    [Theory]
    [InlineData(Target, false)]
    [InlineData(Target, true)]
    [InlineData(Target + @"\tools", false)]
    [InlineData(Target + @"\tools", true)]
    public void ElevatedStep_AnUnsafeExistingFolder_IsNeitherWrittenNorRegistered(string folder, bool reparse)
    {
        var machine = new Machine();
        machine.Folders.Add(folder);
        (reparse ? machine.Reparse : machine.Writable).Add(folder);

        Assert.Equal(ProgramFilesInstaller.ExitUnsafeFolder, machine.Build().RunElevatedStep(UserSid));

        Assert.Empty(machine.Copies);
        Assert.Empty(machine.Tasks);
    }

    [Theory]
    [InlineData("1.5.0.0", 0)]
    [InlineData("1.4.23.0", 1)]
    [InlineData("1.4.1.0", 1)]
    [InlineData(null, 1)]
    public void ElevatedStep_NeverCopiesOverANewerVersion(string? installed, int copies)
    {
        var machine = new Machine { TargetVersion = installed == null ? null : new Version(installed) };

        Assert.Equal(ProgramFilesInstaller.ExitInstalled, machine.Build().RunElevatedStep(UserSid));

        Assert.Equal(copies, machine.Copies.Count);
        Assert.Single(machine.Tasks);
    }

    [Fact]
    public void ElevatedStep_ACopyThatIsNotAdministratorOnly_GetsNoTask()
    {
        var machine = new Machine { CopiedLocation = AutoStartRefusal.UserWritableFolder };

        Assert.Equal(ProgramFilesInstaller.ExitUnsafeFolder, machine.Build().RunElevatedStep(UserSid));

        Assert.Empty(machine.Tasks);
    }

    /// <summary>
    /// The shipped folder checks, not scripted ones, against real folders under the user's temp folder: the wiring is
    /// what keeps an elevated copy out of a folder the user can change.
    /// </summary>
    [Theory]
    [InlineData("existing folder")]
    [InlineData("junction")]
    [InlineData("copied file")]
    public void ElevatedStep_TheRealChecks_RefuseAFolderTheUserCanChange(string scenario)
    {
        var root = Directory.CreateTempSubdirectory("nitrolite_pf_").FullName;
        var target = Path.Combine(root, "NitroLite");
        var elsewhere = Path.Combine(root, "elsewhere");
        try
        {
            if (scenario == "existing folder") Directory.CreateDirectory(target);
            if (scenario == "junction")
            {
                Directory.CreateDirectory(elsewhere);
                using var link = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/c mklink /J \"{target}\" \"{elsewhere}\"")
                    { CreateNoWindow = true, UseShellExecute = false })!;
                link.WaitForExit();
                Assert.True(Directory.Exists(target));
            }

            int copies = 0, tasks = 0;
            var installer = new ProgramFilesInstaller(
                new Runner(),
                isElevated: () => true,
                executablePath: () => SourceExe,
                userId: () => UserSid,
                targetDirectory: () => target,
                isPackaged: () => true,
                executableTrusted: (_, _) => true,
                directoryAdminOnly: scenario == "junction" ? _ => true : null,
                copy: (_, folder) =>
                {
                    copies++;
                    Directory.CreateDirectory(folder);
                    File.WriteAllText(Path.Combine(folder, "NitroLite.exe"), "copy");
                },
                taskService: (_, _) => { tasks++; throw new InvalidOperationException("must not be reached"); },
                removeRunEntry: () => true,
                desktopDirectory: () => root,
                createShortcut: (_, _) => { });

            Assert.Equal(ProgramFilesInstaller.ExitUnsafeFolder, installer.RunElevatedStep(UserSid));
            Assert.Equal(scenario == "copied file" ? 1 : 0, copies);
            Assert.Equal(0, tasks);
        }
        finally
        {
            if (scenario == "junction" && Directory.Exists(target)) Directory.Delete(target); // The link, not its target.
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ElevatedStep_ReportsAFailedTaskAndAFailedCopyApart()
    {
        var task = new Machine { TaskError = "access denied" };
        Assert.Equal(ProgramFilesInstaller.ExitInstalledWithoutAutoStart, task.Build().RunElevatedStep(UserSid));

        var copy = new Machine { CopyThrows = true };
        Assert.Equal(ProgramFilesInstaller.ExitFailed, copy.Build().RunElevatedStep(UserSid));
        Assert.Empty(copy.Tasks);
    }

    [Theory]
    [InlineData(ProgramFilesInstaller.ExitInstalled, ProgramFilesInstallOutcome.Installed)]
    [InlineData(ProgramFilesInstaller.ExitInstalledWithoutAutoStart, ProgramFilesInstallOutcome.InstalledWithoutAutoStart)]
    [InlineData(ProgramFilesInstaller.ExitUnsafeFolder, ProgramFilesInstallOutcome.UnsafeFolder)]
    [InlineData(ProgramFilesInstaller.ExitFailed, ProgramFilesInstallOutcome.Failed)]
    [InlineData(ProgramFilesInstaller.ExitNotElevated, ProgramFilesInstallOutcome.Failed)]
    [InlineData(ProgramFilesInstaller.ExitInvalidRequest, ProgramFilesInstallOutcome.Failed)]
    [InlineData(0, ProgramFilesInstallOutcome.Failed)]
    [InlineData(-532462766, ProgramFilesInstallOutcome.Failed)]
    public async Task Install_ReadsTheOutcomeFromTheExitCode_AndOnlyInstalledRemovesTheRunEntry(
        int exitCode, ProgramFilesInstallOutcome expected)
    {
        var machine = new Machine { Elevated = false };
        machine.Runner.Result = new ProcessRunResult(exitCode, "", "", Started: true);

        var result = await machine.Build().InstallAsync();

        Assert.Equal((SourceExe, Arguments, true), Assert.Single(machine.Runner.Calls));
        Assert.Equal(expected, result.Outcome);
        bool installed = expected is ProgramFilesInstallOutcome.Installed
            or ProgramFilesInstallOutcome.InstalledWithoutAutoStart;
        Assert.Equal(installed ? TargetExe : null, result.ExecutablePath);
        Assert.Equal(expected == ProgramFilesInstallOutcome.Installed ? 1 : 0, machine.RunRemovals);
        Assert.Equal(installed ? 1 : 0, machine.Shortcuts.Count);
        Assert.Empty(machine.Copies);
    }

    [Fact]
    public async Task Install_ADeclinedPrompt_ChangesNothing()
    {
        var machine = new Machine { Elevated = false };
        machine.Runner.Result = new ProcessRunResult(1223, "", "", Started: false, Cancelled: true);

        var result = await machine.Build().InstallAsync();

        Assert.Equal(ProgramFilesInstallOutcome.Cancelled, result.Outcome);
        Assert.Equal(0, machine.RunRemovals);
        Assert.Empty(machine.Shortcuts);
    }

    [Fact]
    public async Task Install_AlreadyElevated_RunsInProcessAndRaisesNoPrompt()
    {
        var machine = new Machine();

        var result = await machine.Build().InstallAsync();

        Assert.Equal(ProgramFilesInstallOutcome.Installed, result.Outcome);
        Assert.Empty(machine.Runner.Calls);
        Assert.Single(machine.Tasks);
        Assert.Equal(1, machine.RunRemovals);
        Assert.Equal((@"C:\Users\someone\Desktop\NitroLite.lnk", TargetExe), Assert.Single(machine.Shortcuts));
    }

    [Fact]
    public async Task Install_AFailedShortcut_DoesNotFailTheInstall()
    {
        var machine = new Machine { ShortcutThrows = true };

        var result = await machine.Build().InstallAsync();

        Assert.Equal(ProgramFilesInstallOutcome.Installed, result.Outcome);
        Assert.Equal(TargetExe, result.ExecutablePath);
    }

    [Fact]
    public async Task Install_WhereItCannot_StartsNothing()
    {
        var machine = new Machine { Elevated = false, SourceTrusted = false };

        var result = await machine.Build().InstallAsync();

        Assert.Equal(ProgramFilesInstallOutcome.Failed, result.Outcome);
        Assert.Empty(machine.Runner.Calls);
    }

    [Fact]
    public void Request_IsAcceptedOnlyInItsExactShape()
    {
        Assert.True(ProgramFilesInstaller.TryParseRequest(Arguments.Split(' '), out var sid));
        Assert.Equal(UserSid, sid);
    }

    [Theory]
    [InlineData("--install-program-files")]
    [InlineData("--install-program-files --user-sid")]
    [InlineData("--install-program-files --user-sid " + UserSid + " --minimized")]
    [InlineData("--minimized --install-program-files --user-sid " + UserSid)]
    [InlineData("--install-program-files --sid " + UserSid)]
    [InlineData("--install-program-files --user-sid S-1-5-18")]
    [InlineData("--install-program-files --user-sid S-1-5-32-544")]
    [InlineData("--install-program-files --user-sid S-1-5-21-abc")]
    [InlineData("--install-program-files --user-sid S-1-5-21-1-2-3-1001\"")]
    [InlineData(@"--install-program-files --user-sid C:\Temp")]
    public void Request_IsRefused(string line) =>
        Assert.False(ProgramFilesInstaller.TryParseRequest(line.Split(' '), out _));

    // ---------------------------------------------------------------- the folder rule

    private sealed class Acls : IAccessReader
    {
        public Dictionary<string, AccessSnapshot> Entries { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string? CurrentUserSid => UserSid;

        public AccessSnapshot? Read(string path, bool directory) =>
            Entries.TryGetValue(path, out var snapshot)
                ? snapshot
                : new AccessSnapshot("S-1-5-18", Array.Empty<AccessGrant>());
    }

    [Theory]
    [InlineData(Target, FileSystemRights.CreateFiles, false)]
    [InlineData(Target, FileSystemRights.CreateDirectories, false)]
    [InlineData(@"C:\Program Files", FileSystemRights.DeleteSubdirectoriesAndFiles, false)]
    [InlineData(@"C:\", FileSystemRights.CreateDirectories, true)]
    [InlineData(Target, FileSystemRights.ReadAndExecute, true)]
    public void Folder_PlantingAndReplacingRightsAreRefused(string path, FileSystemRights rights, bool trusted)
    {
        var acls = new Acls();
        acls.Entries[path] = new AccessSnapshot("S-1-5-18",
            new[] { new AccessGrant(UserSid, rights, Allow: true, InheritOnly: false) });

        Assert.Equal(trusted, DirectoryTrust.IsDirectoryAdministratorOnly(Target, acls, out _));
    }

    [Fact]
    public void Folder_OwnedByTheUser_IsRefused()
    {
        var acls = new Acls();
        acls.Entries[Target] = new AccessSnapshot(UserSid, Array.Empty<AccessGrant>());

        Assert.False(DirectoryTrust.IsDirectoryAdministratorOnly(Target, acls, out _));
    }

    // ---------------------------------------------------------------- the copy

    private static (string Source, string Target) Folders()
    {
        var root = Path.Combine(Path.GetTempPath(), $"nitrolite_copy_{Guid.NewGuid():N}");
        var source = Path.Combine(root, "source");
        Directory.CreateDirectory(Path.Combine(source, "tools"));
        File.WriteAllText(Path.Combine(source, "NitroLite.exe"), "new exe");
        File.WriteAllText(Path.Combine(source, "LICENSE"), "new license");
        File.WriteAllText(Path.Combine(source, "tools", "WinMemoryCleaner.exe"), "cleaner");
        File.WriteAllText(Path.Combine(source, "planted.dll"), "not ours");
        return (source, Path.Combine(root, "target"));
    }

    private static string[] FilesIn(string directory) => Directory
        .GetFiles(directory, "*", SearchOption.AllDirectories)
        .Select(path => Path.GetRelativePath(directory, path).Replace('\\', '/'))
        .Order(StringComparer.Ordinal)
        .ToArray();

    [Fact]
    public void InstallCopy_CopiesOnlyThePackagesFiles_AndLeavesNoPendingUpdate()
    {
        var (source, target) = Folders();
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "NitroLite.exe"), "old exe");

        UpdateService.InstallCopy(source, target);

        Assert.Equal(new[] { "LICENSE", "NitroLite.exe", "tools/WinMemoryCleaner.exe" }, FilesIn(target));
        Assert.Equal("new exe", File.ReadAllText(Path.Combine(target, "NitroLite.exe")));
        Assert.False(UpdateService.IsUpdatePending(target));
        Assert.True(File.Exists(Path.Combine(source, "NitroLite.exe")));
    }

    [Fact]
    public void InstallCopy_AFailureHalfWay_PutsTheOldFilesBack()
    {
        var (source, target) = Folders();
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "NitroLite.exe"), "old exe");
        // A folder where a file belongs: the commit of that file fails after the executable was already swapped.
        Directory.CreateDirectory(Path.Combine(target, "LICENSE"));

        Assert.ThrowsAny<Exception>(() => UpdateService.InstallCopy(source, target));

        Assert.Equal(new[] { "NitroLite.exe" }, FilesIn(target));
        Assert.Equal("old exe", File.ReadAllText(Path.Combine(target, "NitroLite.exe")));
    }

    [Fact]
    public void InstallCopy_RefusesTheSameFolderAndASourceWithoutTheExe()
    {
        var (source, target) = Folders();
        Assert.Throws<InvalidDataException>(() =>
            UpdateService.InstallCopy(source, source.ToUpperInvariant() + Path.DirectorySeparatorChar));

        File.Delete(Path.Combine(source, "NitroLite.exe"));
        Assert.Throws<InvalidDataException>(() => UpdateService.InstallCopy(source, target));
        Assert.False(Directory.Exists(target));
    }

    // ---------------------------------------------------------------- the window

    private sealed class AutoStart : IAutoStartService
    {
        public AutoStartRefusal Refusal { get; set; } = AutoStartRefusal.UserWritableFolder;
        public bool CanInstall { get; set; } = true;
        public bool Enabled { get; set; }
        public ProgramFilesInstallOutcome Outcome { get; set; } = ProgramFilesInstallOutcome.Installed;
        public TaskCompletionSource? Gate { get; set; }
        public int Installs { get; private set; }
        public int Enables { get; private set; }

        public Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default) => Task.FromResult(Enabled);

        public Task<bool> EnableAsync(CancellationToken cancellationToken = default)
        {
            Enables++;
            return Task.FromResult(false);
        }

        public Task<bool> DisableAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public AutoStartRefusal LastRefusal => Refusal;
        public AutoStartRefusal PreflightLocation() => Refusal;
        public bool CanInstallToProgramFiles => CanInstall;

        public async Task<ProgramFilesInstallResult> InstallToProgramFilesAsync(
            CancellationToken cancellationToken = default)
        {
            Installs++;
            if (Gate != null) await Gate.Task;
            bool installed = Outcome is ProgramFilesInstallOutcome.Installed
                or ProgramFilesInstallOutcome.InstalledWithoutAutoStart;
            Enabled = Outcome == ProgramFilesInstallOutcome.Installed;
            return new ProgramFilesInstallResult(Outcome, installed ? TargetExe : null);
        }
    }

    private static async Task<MainViewModel> Window(
        AutoStart autoStart, IDialogService? dialogs, List<string>? relaunches = null, AppSettings? settings = null)
    {
        var vm = new MainViewModel(settings ?? new AppSettings(), hardware: null, platform: null,
            Phase3Fakes.TempSettingsPath(), autoStart: autoStart, dialogs: dialogs);
        if (relaunches != null)
        {
            vm.RelaunchRequest = path => { relaunches.Add(path); return Task.CompletedTask; };
        }

        await vm.InitializeAsync();
        return vm;
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (int i = 0; i < 200 && !condition(); i++) await Task.Delay(20);
        Assert.True(condition());
    }

    [Theory]
    [InlineData(AutoStartRefusal.DownloadOrTempFolder)]
    [InlineData(AutoStartRefusal.WritableFolder)]
    [InlineData(AutoStartRefusal.UserWritableFolder)]
    public async Task Yes_InstallsAndRestartsAsTheInstalledCopy(AutoStartRefusal refusal)
    {
        var autoStart = new AutoStart { Refusal = refusal };
        var dialogs = new Phase3Fakes.FakeDialogs();
        var relaunches = new List<string>();
        using var vm = await Window(autoStart, dialogs, relaunches);

        vm.AutoStartOn = true;
        await WaitForAsync(() => vm.AutoStartStatus == vm.Labels.ProgramFilesOpenInstalled);

        Assert.Equal(vm.Labels.ProgramFilesInstallTitle, Assert.Single(dialogs.Confirms));
        Assert.Equal(1, autoStart.Installs);
        Assert.Equal(TargetExe, Assert.Single(relaunches));
        Assert.True(vm.AutoStartOn);
    }

    [Fact]
    public async Task No_LeavesTheRefusalAsItWas()
    {
        var autoStart = new AutoStart();
        var dialogs = new Phase3Fakes.FakeDialogs { ConfirmResult = false };
        using var vm = await Window(autoStart, dialogs);

        vm.AutoStartOn = true;
        await WaitForAsync(() => dialogs.Confirms.Count == 1);

        Assert.Equal(vm.Labels.AutoStartRefusedUserWritableFolder, vm.AutoStartStatus);
        Assert.Equal(0, autoStart.Installs);
        Assert.False(vm.AutoStartOn);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task NoOfferWithoutADialogOrAnInstallableCopy(bool canInstall, bool hasDialogs)
    {
        var autoStart = new AutoStart { CanInstall = canInstall };
        var dialogs = new Phase3Fakes.FakeDialogs();
        using var vm = await Window(autoStart, hasDialogs ? dialogs : null);

        vm.AutoStartOn = true;
        await WaitForAsync(() => vm.AutoStartStatus == vm.Labels.AutoStartRefusedUserWritableFolder);

        Assert.Empty(dialogs.Confirms);
        Assert.Equal(0, autoStart.Installs);
    }

    [Theory]
    [InlineData(ProgramFilesInstallOutcome.Cancelled)]
    [InlineData(ProgramFilesInstallOutcome.UnsafeFolder)]
    [InlineData(ProgramFilesInstallOutcome.Failed)]
    public async Task AnInstallThatDidNotHappen_SaysSo_AndTheSwitchShowsTheRealState(ProgramFilesInstallOutcome outcome)
    {
        var autoStart = new AutoStart { Outcome = outcome };
        var relaunches = new List<string>();
        using var vm = await Window(autoStart, new Phase3Fakes.FakeDialogs(), relaunches);
        var expected = outcome switch
        {
            ProgramFilesInstallOutcome.Cancelled => vm.Labels.ProgramFilesCancelled,
            ProgramFilesInstallOutcome.UnsafeFolder => vm.Labels.ProgramFilesUnsafeFolder,
            _ => vm.Labels.ProgramFilesFailed
        };

        vm.AutoStartOn = true;
        await WaitForAsync(() => vm.AutoStartStatus == expected);

        Assert.Empty(relaunches);
        Assert.False(vm.AutoStartOn);
    }

    [Fact]
    public async Task InstalledWithoutAutoStart_StillRestarts()
    {
        var autoStart = new AutoStart { Outcome = ProgramFilesInstallOutcome.InstalledWithoutAutoStart };
        var relaunches = new List<string>();
        using var vm = await Window(autoStart, new Phase3Fakes.FakeDialogs(), relaunches);

        vm.AutoStartOn = true;
        await WaitForAsync(() => relaunches.Count == 1
            && vm.AutoStartStatus == vm.Labels.ProgramFilesInstalledWithoutAutoStart);

        Assert.False(vm.AutoStartOn);
    }

    [Fact]
    public async Task ASecondClickWhileInstalling_StartsNoSecondInstall()
    {
        var autoStart = new AutoStart { Gate = new TaskCompletionSource() };
        var dialogs = new Phase3Fakes.FakeDialogs();
        using var vm = await Window(autoStart, dialogs);

        vm.AutoStartOn = true;
        await WaitForAsync(() => autoStart.Installs == 1);
        vm.AutoStartOn = false;
        vm.AutoStartOn = true;

        Assert.Equal(vm.Labels.ProgramFilesInstalling, vm.AutoStartStatus);
        autoStart.Gate.SetResult();
        await WaitForAsync(() => vm.AutoStartStatus == vm.Labels.ProgramFilesOpenInstalled);
        Assert.Equal(1, autoStart.Installs);
        Assert.Single(dialogs.Confirms);
    }

    [Fact]
    public async Task Onboarding_OffersTheSameInstall_AfterTheWalkthroughIsSaved()
    {
        var autoStart = new AutoStart();
        var settings = new AppSettings();
        var savedFirst = false;
        using var vm = await Window(autoStart, new Phase3Fakes.FakeDialogs(), settings: settings);
        vm.RelaunchRequest = _ =>
        {
            savedFirst = settings.OnboardingCompleted && !vm.ShowOnboarding;
            return Task.CompletedTask;
        };
        vm.OnboardingAutoStartOn = true;

        vm.OnboardingFinishCommand.Execute(null);
        await WaitForAsync(() => vm.AutoStartStatus == vm.Labels.ProgramFilesOpenInstalled);

        Assert.True(savedFirst);
        Assert.Equal(1, autoStart.Enables);
        Assert.Equal(1, autoStart.Installs);
    }

    [Fact]
    public async Task TheAdapter_WithoutAnInstaller_OffersNothing()
    {
        IAutoStartService adapter = new ElevatedAutoStartService(
            new ElevatedStartupService(new Runner(), registerTask: (_, _, _, _) => "unused"),
            repairLegacyRunEntry: () => true);

        Assert.False(adapter.CanInstallToProgramFiles);
        Assert.Equal(ProgramFilesInstallOutcome.Failed, (await adapter.InstallToProgramFilesAsync()).Outcome);
    }
}
