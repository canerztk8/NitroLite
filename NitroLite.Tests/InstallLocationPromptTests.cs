using System.IO;
using NitroLite.Core;
using NitroLite.Desktop.ViewModels;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The warning about the folder NitroLite runs from, and the install it offers. Nothing here touches Program Files,
/// the task store, the registry or a window.
/// </summary>
public class InstallLocationPromptTests
{
    private const string UserSid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
    private const string Target = @"C:\Program Files\NitroLite";
    private const string Desktop = @"C:\Users\someone\Desktop\NitroLite";

    // ---------------------------------------------------------------- which folder gets which advice

    private static ProgramFilesInstaller Installer(
        string folder, AutoStartRefusal location = AutoStartRefusal.UserWritableFolder, bool trusted = true,
        bool packaged = true, string exeName = "NitroLite.exe") => new(
        isElevated: () => false,
        executablePath: () => folder + @"\" + exeName,
        userId: () => UserSid,
        targetDirectory: () => Target,
        isPackaged: () => packaged,
        executableTrusted: (_, _) => trusted,
        checkLocation: _ => location);

    [Theory]
    [InlineData(Desktop, AutoStartRefusal.UserWritableFolder)]
    [InlineData(@"C:\Users\someone\Downloads\NitroLite", AutoStartRefusal.UserWritableFolder)]
    [InlineData(@"E:\Apps\NitroLite", AutoStartRefusal.UserWritableFolder)]
    public void ACopyOutsideAnInstallFolder_IsOfferedTheInstall(string folder, AutoStartRefusal location)
    {
        var advice = Installer(folder, location).Advise();

        Assert.Equal(InstallLocationKind.OfferInstall, advice.Kind);
        Assert.Equal(folder, advice.Folder);
    }

    [Fact]
    public void AFolderOtherAccountsCanChange_IsToldToMoveFirst_AndNeverOfferedAnInstall()
    {
        var installer = Installer(@"D:\NitroLite", AutoStartRefusal.WritableFolder, trusted: false);

        Assert.Equal(InstallLocationKind.MoveFirst, installer.Advise().Kind);
        Assert.False(installer.CanInstall);
    }

    [Theory]
    [InlineData(Target, AutoStartRefusal.UserWritableFolder, true, true)]
    [InlineData(@"C:\Program Files\Tools\NitroLite", AutoStartRefusal.None, true, true)]
    [InlineData(Desktop, AutoStartRefusal.UserWritableFolder, true, false)]
    [InlineData(@"C:\Users\someone\scoop\apps\nitrolite\current", AutoStartRefusal.UserWritableFolder, true, true)]
    [InlineData(@"D:\Paketler\apps\nitrolite\1.4.25", AutoStartRefusal.WritableFolder, false, true)]
    [InlineData(@"C:\Users\someone\AppData\Local\Microsoft\WinGet\Packages\canerztk8.NitroLite_x\NitroLite",
        AutoStartRefusal.UserWritableFolder, true, true)]
    public void NothingIsSaid(string folder, AutoStartRefusal location, bool trusted, bool packaged) =>
        Assert.Equal(InstallLocationAdvice.None, Installer(folder, location, trusted, packaged).Advise());

    [Fact]
    public void ADevelopmentBuildInAFolderOthersCanChange_IsLeftAlone() => Assert.Equal(InstallLocationAdvice.None,
        Installer(@"D:\dev\NitroLite", AutoStartRefusal.WritableFolder, trusted: false, packaged: false).Advise());

    [Fact]
    public void ARenamedCopyInAPrivateFolder_IsLeftAlone() =>
        Assert.Equal(InstallLocationAdvice.None, Installer(Desktop, exeName: "NitroLite (1).exe").Advise());

    // ---------------------------------------------------------------- the window

    private sealed class AutoStart : IAutoStartService
    {
        public InstallLocationAdvice Advice { get; set; } = new(InstallLocationKind.OfferInstall, Desktop);
        public ProgramFilesInstallOutcome Outcome { get; set; } = ProgramFilesInstallOutcome.Installed;
        public int Installs { get; private set; }

        public Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> EnableAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> DisableAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public AutoStartRefusal LastRefusal => AutoStartRefusal.UserWritableFolder;
        public bool CanInstallToProgramFiles => Advice.Kind == InstallLocationKind.OfferInstall;
        public InstallLocationAdvice AdviseInstallLocation() => Advice;

        public Task<ProgramFilesInstallResult> InstallToProgramFilesAsync(CancellationToken cancellationToken = default)
        {
            Installs++;
            return Task.FromResult(new ProgramFilesInstallResult(Outcome,
                Outcome == ProgramFilesInstallOutcome.Installed ? Target + @"\NitroLite.exe" : null));
        }
    }

    private static async Task<MainViewModel> Window(
        AutoStart autoStart, Phase3Fakes.FakeDialogs dialogs, AppSettings? settings = null, bool firstRun = false)
    {
        settings ??= new AppSettings();
        settings.OnboardingCompleted = !firstRun;
        var vm = new MainViewModel(settings, hardware: null, platform: null, Phase3Fakes.TempSettingsPath(),
            autoStart: autoStart, dialogs: dialogs);
        await vm.InitializeAsync();
        return vm;
    }

    [Fact]
    public async Task Yes_InstallsAndRestartsAsTheInstalledCopy()
    {
        var autoStart = new AutoStart();
        var dialogs = new Phase3Fakes.FakeDialogs();
        var relaunches = new List<string>();
        using var vm = await Window(autoStart, dialogs);
        vm.RelaunchRequest = path => { relaunches.Add(path); return Task.CompletedTask; };

        await vm.OfferInstallLocationAsync();

        var asked = Assert.Single(dialogs.Choices);
        Assert.Contains(Desktop, asked.Message);
        Assert.Equal((vm.Labels.ProgramFilesInstallYes, vm.Labels.ProgramFilesInstallNo), (asked.Confirm, asked.Cancel));
        Assert.Equal(1, autoStart.Installs);
        Assert.Single(relaunches);
    }

    [Fact]
    public async Task No_IsRememberedForThatFolder_ButNotForAnother()
    {
        var autoStart = new AutoStart();
        var dialogs = new Phase3Fakes.FakeDialogs { ConfirmResult = false };
        var settings = new AppSettings();

        using (var first = await Window(autoStart, dialogs, settings)) await first.OfferInstallLocationAsync();
        Assert.NotNull(settings.InstallPromptDismissed);
        Assert.DoesNotContain("someone", settings.InstallPromptDismissed);

        using (var again = await Window(autoStart, dialogs, settings)) await again.OfferInstallLocationAsync();
        Assert.Single(dialogs.Confirms);

        autoStart.Advice = new(InstallLocationKind.OfferInstall, @"E:\Apps\NitroLite");
        using (var moved = await Window(autoStart, dialogs, settings)) await moved.OfferInstallLocationAsync();
        Assert.Equal(2, dialogs.Confirms.Count);
        Assert.Equal(0, autoStart.Installs);
    }

    [Fact]
    public async Task AQuestionThatCouldNotBeShown_IsAskedAgain()
    {
        var dialogs = new Phase3Fakes.FakeDialogs { CannotShow = true };
        var settings = new AppSettings();
        using var vm = await Window(new AutoStart(), dialogs, settings);

        await vm.OfferInstallLocationAsync();

        Assert.Single(dialogs.Confirms);
        Assert.Null(settings.InstallPromptDismissed);
    }

    [Fact]
    public async Task ShowingTheWindowAgain_DoesNotAskTwice()
    {
        var autoStart = new AutoStart { Advice = new(InstallLocationKind.MoveFirst, @"D:\NitroLite") };
        var dialogs = new Phase3Fakes.FakeDialogs { ConfirmResult = false };
        using var vm = await Window(autoStart, dialogs);

        await vm.OfferInstallLocationAsync();
        await vm.OfferInstallLocationAsync();

        Assert.Single(dialogs.Confirms);
    }

    [Theory]
    [InlineData(InstallLocationKind.OfferInstall)]
    [InlineData(InstallLocationKind.MoveFirst)]
    public async Task AQuestionThatWasNotShown_IsAskedWhenTheWindowIsOpenedAgain(InstallLocationKind kind)
    {
        var dialogs = new Phase3Fakes.FakeDialogs { CannotShow = true };
        using var vm = await Window(new AutoStart { Advice = new(kind, Desktop) }, dialogs);

        await vm.OfferInstallLocationAsync();
        await vm.OfferInstallLocationAsync();

        Assert.Equal(2, dialogs.Confirms.Count);
        Assert.All(dialogs.Unprompted, Assert.True);
    }

    [Fact]
    public async Task TheNo_IsWrittenToTheSettingsFile()
    {
        var path = Phase3Fakes.TempSettingsPath();
        var settings = new AppSettings { OnboardingCompleted = true };
        using var vm = new MainViewModel(settings, hardware: null, platform: null, path,
            autoStart: new AutoStart(), dialogs: new Phase3Fakes.FakeDialogs { ConfirmResult = false });
        await vm.InitializeAsync();

        await vm.OfferInstallLocationAsync();

        for (int i = 0; i < 200 && !Written(); i++) await Task.Delay(20);
        Assert.True(Written());

        bool Written() => File.Exists(path) && File.ReadAllText(path).Contains(settings.InstallPromptDismissed!);
    }

    [Fact]
    public async Task NothingIsAskedBeforeTheWindowHasFinishedStarting()
    {
        var dialogs = new Phase3Fakes.FakeDialogs();
        var settings = new AppSettings { OnboardingCompleted = true };
        using var vm = new MainViewModel(settings, hardware: null, platform: null, Phase3Fakes.TempSettingsPath(),
            autoStart: new AutoStart { Advice = new(InstallLocationKind.MoveFirst, Desktop) }, dialogs: dialogs);

        var offer = vm.OfferInstallLocationAsync();
        await Task.Delay(200);
        Assert.Empty(dialogs.Confirms);

        await vm.InitializeAsync();
        await offer;
        Assert.Single(dialogs.Confirms);
    }

    [Fact]
    public async Task ANoToTheSwitchInTheWalkthrough_IsNotFollowedByASecondQuestion()
    {
        var dialogs = new Phase3Fakes.FakeDialogs { ConfirmResult = false };
        using var vm = await Window(new AutoStart(), dialogs, firstRun: true);
        vm.OnboardingAutoStartOn = true;

        vm.OnboardingFinishCommand.Execute(null);
        for (int i = 0; i < 200 && dialogs.Confirms.Count == 0; i++) await Task.Delay(20);
        await Task.Delay(300);

        Assert.Equal(vm.Labels.ProgramFilesInstallTitle, Assert.Single(dialogs.Confirms));
        Assert.False(Assert.Single(dialogs.Unprompted));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task AFolderThatCannotBeInstalledFrom_IsExplained_AndDontShowAgainIsHonoured(
        bool dontShow, bool remembered)
    {
        var autoStart = new AutoStart { Advice = new(InstallLocationKind.MoveFirst, @"D:\NitroLite") };
        var dialogs = new Phase3Fakes.FakeDialogs { ConfirmResult = dontShow };
        var settings = new AppSettings();
        using var vm = await Window(autoStart, dialogs, settings);

        await vm.OfferInstallLocationAsync();

        var asked = Assert.Single(dialogs.Choices);
        Assert.Equal((vm.Labels.InstallLocationDontShow, vm.Labels.InstallLocationOk), (asked.Confirm, asked.Cancel));
        Assert.Contains(@"D:\NitroLite", asked.Message);

        // The instruction names the tray command as the tray menu writes it.
        Assert.Contains(vm.Labels.TrayCleanExit, asked.Message);
        Assert.Equal(remembered, settings.InstallPromptDismissed != null);
        Assert.Equal(0, autoStart.Installs);
    }

    [Fact]
    public async Task NothingToSay_AsksNothing()
    {
        var dialogs = new Phase3Fakes.FakeDialogs();
        using var vm = await Window(new AutoStart { Advice = InstallLocationAdvice.None }, dialogs);

        await vm.OfferInstallLocationAsync();

        Assert.Empty(dialogs.Confirms);
    }

    [Fact]
    public async Task TheWalkthroughComesFirst_AndTheQuestionFollowsIt()
    {
        var dialogs = new Phase3Fakes.FakeDialogs { ConfirmResult = false };
        using var vm = await Window(new AutoStart(), dialogs, firstRun: true);

        await vm.OfferInstallLocationAsync();
        Assert.Empty(dialogs.Confirms);

        vm.OnboardingAutoStartOn = false;
        vm.OnboardingFinishCommand.Execute(null);
        for (int i = 0; i < 200 && dialogs.Confirms.Count == 0; i++) await Task.Delay(20);

        Assert.Equal(vm.Labels.InstallLocationTitle, Assert.Single(dialogs.Confirms));
    }

    [Fact]
    public async Task AFailedInstall_IsSaidOnTheOpenPage()
    {
        var autoStart = new AutoStart { Outcome = ProgramFilesInstallOutcome.Cancelled };
        var settings = new AppSettings();
        using var vm = await Window(autoStart, new Phase3Fakes.FakeDialogs(), settings);

        await vm.OfferInstallLocationAsync();

        Assert.Equal(vm.Labels.ProgramFilesCancelled, vm.Status);
        Assert.Null(settings.InstallPromptDismissed);
    }
}
