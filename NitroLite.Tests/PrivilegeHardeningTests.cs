using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using NitroLite.Core;
using NitroLite.Core.Hardware.Wmi;
using NitroLite.Desktop;
using NitroLite.Desktop.ViewModels;
using NitroLite.Windows;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The privilege hardening pass ("Paket A" of the 2026-12-08 audit): who may change the files NitroLite launches
/// with an administrator token, what the elevated scripts take for granted, who owns the single-instance slot, and
/// what the sign-in task may point at.
/// <para>
/// Nothing here registers a task, raises a prompt or starts an elevated process. The folder tests work on real files
/// with real ACLs; the rule tests feed the rules through a scripted reader, because a machine cannot be given an ACL
/// it does not have just for a test.
/// </para>
/// </summary>
public class PrivilegeHardeningTests
{
    private static readonly string LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>An account that exists on no machine: a stand-in for "some other local user".</summary>
    private const string OtherAccountSid = "S-1-5-21-2143444444-1111111111-2222222222-1005";

    // ---------------------------------------------------------------- SEC-35: an allow list, read everywhere, fail closed

    [Fact]
    public void DirectoryTrust_RefusesAFileAnotherAccountCanModify()
    {
        // The finding: the old check only knew four well-known groups (Users, Everyone, Authenticated Users,
        // Interactive). A Modify grant written for one specific account, a domain group or a service account matched
        // none of them and the folder was called trusted.
        using var exe = CreateExecutable(LocalAppData, ModifyGrant(OtherAccountSid));

        Assert.False(DirectoryTrust.IsExecutableTrusted(exe.Path, out var reason));
        Assert.Contains(OtherAccountSid, reason, StringComparison.Ordinal);
        Assert.False(WmiWorkerLauncher.IsTrustedHelperLocation(exe.Path));
    }

    [Fact]
    public void DirectoryTrust_RefusesAFolderUnderTheProfileThatAnotherAccountCanModify()
    {
        // The profile shortcut ("under the profile is trusted, no ACL is read") is gone: a share the user granted
        // to another account is visible now.
        using var exe = CreateExecutable(LocalAppData, ModifyGrant(OtherAccountSid), grantOnFolder: true);

        Assert.False(DirectoryTrust.IsExecutableTrusted(exe.Path, out var reason));
        Assert.NotNull(reason);
        Assert.False(WmiWorkerLauncher.IsTrustedHelperLocation(exe.Path));
    }

    [Fact]
    public void DirectoryTrust_APortableInstallUnderTheProfileStaysTrustedForTheHelper()
    {
        // The other half of the change. The UAC-asking worker path has to keep working for a portable or Scoop
        // build: the signed-in user may write there, and that is the boundary the user already sits behind.
        using var exe = CreateExecutable(LocalAppData);

        Assert.True(DirectoryTrust.IsExecutableTrusted(exe.Path, out var reason), reason);
        Assert.True(WmiWorkerLauncher.IsTrustedHelperLocation(exe.Path));
    }

    [Fact]
    public void DirectoryTrust_APathThatCannotBeReadIsNotTrusted()
    {
        // Fail closed. An unreadable ACL used to answer "trusted", which handed out an administrator token for a
        // location nobody had looked at. A path that does not exist is the same case: nothing was verified.
        string missing = Path.Combine(LocalAppData, "NitroLiteTrustTest-" + Guid.NewGuid().ToString("N"), "NitroLite.exe");

        Assert.False(DirectoryTrust.IsExecutableTrusted(missing));
        Assert.False(WmiWorkerLauncher.IsTrustedHelperLocation(missing));
        Assert.False(WmiWorkerLauncher.IsTrustedHelperLocation(""));
    }

    [Theory]
    [InlineData(UserSid)]
    [InlineData(SystemSid)]
    [InlineData(AdministratorsSid)]
    [InlineData(TrustedInstallerSid)]
    public void AllowList_TrustsAChangeRightHeldByTheUserOrByASystemPrincipal(string sid)
    {
        // The four names on the list. Each one may hold every right on the file and on the folders.
        var exe = @"C:\Apps\NitroLite\NitroLite.exe";
        var acl = CleanInstall(exe, extraOnFile: Grant(sid, FileSystemRights.FullControl));

        Assert.True(DirectoryTrust.IsExecutableTrusted(exe, acl, out var reason), reason);
    }

    [Theory]
    [InlineData(UsersSid)]
    [InlineData(AuthenticatedUsersSid)]
    [InlineData(EveryoneSid)]
    [InlineData(InteractiveSid)]
    [InlineData(OtherAccountSid)]
    [InlineData("S-1-3-0")]            // CREATOR OWNER
    [InlineData("S-1-5-21-8-8-8-8-1234-1010")]   // a domain group
    public void AllowList_RefusesAChangeRightHeldByAnybodyElse(string sid)
    {
        // The list is an allow list: it does not matter whether the account is one the old code had heard of.
        var exe = @"C:\Apps\NitroLite\NitroLite.exe";

        Assert.False(DirectoryTrust.IsExecutableTrusted(exe, CleanInstall(exe, extraOnFile: Grant(sid, FileSystemRights.Modify)), out var onFile));
        Assert.Contains(PrincipalName(sid), onFile, StringComparison.Ordinal);

        Assert.False(DirectoryTrust.IsExecutableTrusted(exe, CleanInstall(exe, extraOnFolder: Grant(sid, FileSystemRights.Modify)), out _));
        Assert.False(DirectoryTrust.IsExecutableTrusted(exe, CleanInstall(exe, extraAbove: Grant(sid, FileSystemRights.Modify)), out _));
    }

    [Theory]
    [InlineData(FileSystemRights.WriteData)]                    // create files in the folder above: adds a sibling, replaces nothing
    [InlineData(FileSystemRights.AppendData)]                   // create folders
    [InlineData(FileSystemRights.WriteAttributes)]
    public void AllowList_DoesNotCountACreateRightOnAFolderAboveTheExecutable(FileSystemRights right)
    {
        // A stock C:\ grants Authenticated Users "create folders" on itself. Counting that would refuse Program Files.
        var exe = @"C:\Apps\NitroLite\NitroLite.exe";

        Assert.True(DirectoryTrust.IsExecutableTrusted(exe, CleanInstall(exe, extraAbove: Grant(AuthenticatedUsersSid, right)), out var reason), reason);
    }

    [Theory]
    [InlineData(FileSystemRights.DeleteSubdirectoriesAndFiles)]
    [InlineData(FileSystemRights.ChangePermissions)]
    [InlineData(FileSystemRights.TakeOwnership)]
    [InlineData(FileSystemRights.Delete)]
    public void AllowList_RefusesARightOnAFolderAboveTheExecutableThatRemovesTheTreeBelowIt(FileSystemRights right)
    {
        var exe = @"C:\Apps\NitroLite\NitroLite.exe";

        Assert.False(DirectoryTrust.IsExecutableTrusted(exe, CleanInstall(exe, extraAbove: Grant(AuthenticatedUsersSid, right)), out _));
    }

    [Fact]
    public void AllowList_ReadsAnInheritOnlyEntryWhereItLandsNotWhereItIsWritten()
    {
        // The drive root's "Authenticated Users:(OI)(CI)(IO)(M)" is a template for what is created directly under the
        // root, not a right on the root. The folder that receives it carries it as an inherited entry of its own.
        var exe = @"C:\Apps\NitroLite\NitroLite.exe";
        var template = new AccessGrant(AuthenticatedUsersSid, FileSystemRights.Modify, Allow: true, InheritOnly: true);

        Assert.True(DirectoryTrust.IsExecutableTrusted(exe, CleanInstall(exe, extraAbove: template), out var reason), reason);
        Assert.False(DirectoryTrust.IsExecutableTrusted(
            exe, CleanInstall(exe, extraAbove: template with { InheritOnly = false }), out _));
    }

    [Fact]
    public void AllowList_RefusesAnOwnerOutsideTheList()
    {
        // An owner can rewrite the permissions and then write whatever they like, so the owner is read like an entry.
        const string exe = @"C:\Apps\NitroLite\NitroLite.exe";

        Assert.False(DirectoryTrust.IsExecutableTrusted(exe, CleanInstall(exe, fileOwner: OtherAccountSid), out var onFile));
        Assert.Contains("owned by", onFile, StringComparison.Ordinal);

        Assert.False(DirectoryTrust.IsExecutableTrusted(exe, CleanInstall(exe, folderOwner: OtherAccountSid), out _));
        Assert.False(DirectoryTrust.IsExecutableTrusted(exe, CleanInstall(exe, fileOwner: null), out _));
    }

    [Fact]
    public void AllowList_RefusesADescriptorItCannotRead()
    {
        const string exe = @"C:\Apps\NitroLite\NitroLite.exe";
        const string folder = @"C:\Apps\NitroLite";
        const string above = @"C:\Apps";

        Assert.False(DirectoryTrust.IsExecutableTrusted(exe, CleanInstall(exe).Unreadable(exe), out var onFile));
        Assert.Contains(exe, onFile, StringComparison.Ordinal);
        Assert.False(DirectoryTrust.IsExecutableTrusted(exe, CleanInstall(exe).Unreadable(folder), out _));
        Assert.False(DirectoryTrust.IsExecutableTrusted(exe, CleanInstall(exe).Unreadable(above), out _));
        Assert.False(DirectoryTrust.IsExecutableTrusted(exe, new ThrowingReader(), out _));
    }

    [Theory]
    [InlineData(GenericWrite)]
    [InlineData(GenericAll)]
    public void AllowList_ReadsTheGenericRightsAsTheRightsTheyStandFor(FileSystemRights generic)
    {
        // An entry written by a tool can carry GENERIC_WRITE unmapped. The old reading only knew GENERIC_ALL.
        const string exe = @"C:\Apps\NitroLite\NitroLite.exe";

        Assert.False(DirectoryTrust.IsExecutableTrusted(exe, CleanInstall(exe, extraOnFile: Grant(UsersSid, generic)), out _));
        Assert.False(DirectoryTrust.IsAdministratorOnly(exe, CleanInstall(exe, extraOnFolder: Grant(UsersSid, generic)), out _));
    }

    // ---------------------------------------------------------------- SEC-30: the stricter question for the sign-in task

    [Fact]
    public void AdministratorOnly_RefusesAnInstallTheUserCanChange_WhereTheHelperQuestionAcceptsIt()
    {
        // The two questions differ in exactly the signed-in user. A portable install under the profile is a home for
        // the helper the user approves with a prompt, and is not a home for a task that runs with no prompt.
        const string exe = @"C:\Apps\NitroLite\NitroLite.exe";

        Assert.True(DirectoryTrust.IsExecutableTrusted(exe, CleanInstall(exe, userMayChange: true), out _));
        Assert.False(DirectoryTrust.IsAdministratorOnly(exe, CleanInstall(exe, userMayChange: true), out var reason));
        Assert.Contains(UserSid, reason, StringComparison.Ordinal);

        // Only the folder: the user cannot overwrite the file, but can delete it or put a file beside it.
        var folderOnly = CleanInstall(exe, extraOnFolder: Grant(UserSid, FileSystemRights.Modify));
        Assert.True(DirectoryTrust.IsExecutableTrusted(exe, folderOnly, out _));
        Assert.False(DirectoryTrust.IsAdministratorOnly(exe, folderOnly, out _));
    }

    [Fact]
    public void AdministratorOnly_AcceptsAnInstallOnlyAdministratorsAndTheSystemCanChange()
    {
        const string exe = @"C:\Apps\NitroLite\NitroLite.exe";
        var acl = CleanInstall(exe);

        Assert.True(DirectoryTrust.IsAdministratorOnly(exe, acl, out var reason), reason);
        Assert.True(DirectoryTrust.IsExecutableTrusted(exe, acl, out reason), reason);
    }

    [Fact]
    public void AdministratorOnly_RefusesAFolderWhereAFileCanBePlantedBesideTheExecutable()
    {
        // Creating a file next to NitroLite.exe is enough to put a library or a configuration file in the elevated
        // process's folder, so the executable's own folder is held to "nobody may add anything". The same right on a
        // folder above only adds a sibling, and is not counted.
        const string exe = @"C:\Apps\NitroLite\NitroLite.exe";

        Assert.False(DirectoryTrust.IsAdministratorOnly(
            exe, CleanInstall(exe, extraOnFolder: Grant(UsersSid, FileSystemRights.WriteData)), out _));
        Assert.True(DirectoryTrust.IsAdministratorOnly(
            exe, CleanInstall(exe, extraAbove: Grant(UsersSid, FileSystemRights.WriteData)), out _));
    }

    [Fact]
    public void AdministratorOnly_ASystemFileOnlyAdministratorsCanChangePasses()
    {
        // A real descriptor read from the disk: the Windows system files are owned by TrustedInstaller and hand
        // everybody else read and execute only. This is the shape a Program Files install has.
        string systemFile = Path.Combine(Environment.SystemDirectory, "cmd.exe");

        Assert.True(DirectoryTrust.IsAdministratorOnly(systemFile, out var reason), reason);
        Assert.True(DirectoryTrust.IsExecutableTrusted(systemFile, out reason), reason);
    }

    [Fact]
    public void AdministratorOnly_ARealPortableInstallIsNotAdministratorOnly()
    {
        using var exe = CreateExecutable(LocalAppData);

        Assert.False(DirectoryTrust.IsAdministratorOnly(exe.Path, out var reason));
        Assert.Contains(LocalAppData, reason, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- SEC-30 / TEST-13: the gate reads the real permissions

    [Fact]
    public async Task Enable_RefusesAFolderEveryAccountCanChange_AndRegistersNothing()
    {
        // TEST-13: no test reached the permission gate before this one — the one refusing test was turned away
        // earlier, by the name test for Downloads. Here the gate is the real one (no scripted answer) and the file
        // and its permissions are real: a folder created for the test under ProgramData, opened to Everybody.
        using var exe = CreateExecutable(ProgramData, EveryoneModify, grantOnFolder: true);
        var runner = new TaskStoreRunner(registered: false, xml: null);
        int registered = 0;
        var service = new ElevatedStartupService(
            runner,
            isElevated: () => true,
            executablePath: () => exe.Path,
            userId: () => UserSid,
            registerTask: (_, _, _, _) => { registered++; return null; });

        var result = await service.EnableAsync(startMinimized: false);

        Assert.Equal(ElevatedStartupOutcome.Failed, result.Outcome);
        Assert.Equal(AutoStartRefusal.WritableFolder, service.LastRefusal);
        Assert.Equal(0, registered);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task Enable_RefusesAPortableInstallUnderTheProfile_AndNamesTheUserAsTheOneWhoCanChangeIt()
    {
        // The deliberate change of this build: the profile is no longer waved through. The folder is clean by the
        // helper's standard (the signed-in user, the system and the administrators, nobody else) and is still not a
        // home for a task that runs with an administrator token and no prompt.
        using var exe = CreateExecutable(LocalAppData);
        var runner = new TaskStoreRunner(registered: false, xml: null);
        int registered = 0;
        var service = new ElevatedStartupService(
            runner,
            isElevated: () => true,
            executablePath: () => exe.Path,
            userId: () => UserSid,
            registerTask: (_, _, _, _) => { registered++; return null; });

        var result = await service.EnableAsync(startMinimized: false);

        Assert.Equal(ElevatedStartupOutcome.Failed, result.Outcome);
        Assert.Equal(AutoStartRefusal.UserWritableFolder, service.LastRefusal);
        Assert.Equal(0, registered);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task Enable_RegistersAnExecutableOnlyAdministratorsCanChange()
    {
        // The gate is not a blanket refusal: a real system file, owned by TrustedInstaller and writable by nobody
        // else, goes through to registration. The registrar and the runner are scripts, so nothing is registered.
        string systemFile = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        string? registeredPath = null;
        var runner = new TaskStoreRunner(registered: false, xml: null);
        var service = new ElevatedStartupService(
            runner,
            isElevated: () => true,
            executablePath: () => systemFile,
            userId: () => UserSid,
            registerTask: (_, path, _, _) => { registeredPath = path; return null; });

        var result = await service.EnableAsync(startMinimized: false);

        Assert.True(result.Applied, result.Detail);
        Assert.Equal(systemFile, registeredPath);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task AnEntryThatIsRegistered_IsReadBackAndJudgedByTheSameGate()
    {
        const string command = @"C:\Program Files\NitroLite\NitroLite.exe";
        var runner = new TaskStoreRunner(registered: true, xml: TaskXml(command));
        string? judged = null;
        var service = new ElevatedStartupService(
            runner,
            isElevated: () => false,
            executablePath: () => command,
            userId: () => UserSid,
            registerTask: (_, _, _, _) => null,
            checkLocation: path => { judged = path; return AutoStartRefusal.None; });

        var registration = await service.InspectRegistrationAsync();

        Assert.Equal(AutoStartRegistration.Trusted, registration);
        Assert.Equal(command, judged);
        // Reading a task is allowed to the account it runs as: the query is never elevated.
        Assert.All(runner.Calls, call => Assert.False(call.Elevate));
    }

    [Theory]
    [InlineData("<Exec><Command>&quot;C:\\Program Files\\NitroLite\\NitroLite.exe&quot;</Command></Exec>",
        "\"C:\\Program Files\\NitroLite\\NitroLite.exe\"")]
    [InlineData("<Exec><Command>\"C:\\Program Files\\NitroLite\\NitroLite.exe\"</Command></Exec>",
        "\"C:\\Program Files\\NitroLite\\NitroLite.exe\"")]
    [InlineData("<Exec><Command>C:\\Apps\\NitroLite.exe</Command></Exec>", @"C:\Apps\NitroLite.exe")]
    [InlineData("<Exec><Command>C:\\A &amp; B\\NitroLite.exe</Command></Exec>", @"C:\A & B\NitroLite.exe")]
    [InlineData("<Exec><Command></Command></Exec>", "")]
    [InlineData("<Exec><Arguments>--autostart</Arguments></Exec>", "")]
    public void TheRegisteredCommand_IsReadAsThePathTheTaskEngineRuns(string xml, string expected)
    {
        Assert.Equal(expected, ElevatedStartupService.ReadCommandFromTaskXml(xml));
    }

    [Fact]
    public async Task AnEntryNamedWithAnEnvironmentVariable_IsJudgedAtThePathItExpandsTo()
    {
        var runner = new TaskStoreRunner(registered: true, xml: TaskXml(@"%LOCALAPPDATA%\NitroLite\NitroLite.exe"));
        string? judged = null;
        var service = new ElevatedStartupService(
            runner, isElevated: () => false, executablePath: () => InstalledExe, userId: () => UserSid,
            registerTask: (_, _, _, _) => null, checkLocation: path => { judged = path; return AutoStartRefusal.None; });

        await service.InspectRegistrationAsync();

        Assert.Equal(Path.Combine(LocalAppData, "NitroLite", "NitroLite.exe"), judged);
    }

    [Fact]
    public async Task AnEntryPointingWhereTheUserCanChangeTheFile_IsNotTrusted()
    {
        var runner = new TaskStoreRunner(registered: true, xml: TaskXml(@"C:\Users\someone\NitroLite\NitroLite.exe"));
        var service = new ElevatedStartupService(
            runner, isElevated: () => false, executablePath: () => InstalledExe, userId: () => UserSid,
            registerTask: (_, _, _, _) => null, checkLocation: _ => AutoStartRefusal.UserWritableFolder);

        Assert.Equal(AutoStartRegistration.Untrusted, await service.InspectRegistrationAsync());
    }

    [Fact]
    public async Task AnEntryThatCannotBeRead_IsNotTrusted()
    {
        // A definition nobody could read is one nobody can vouch for, and the entry still runs at sign-in.
        var runner = new TaskStoreRunner(registered: true, xml: null);
        var service = new ElevatedStartupService(
            runner, isElevated: () => false, executablePath: () => InstalledExe, userId: () => UserSid,
            registerTask: (_, _, _, _) => null, checkLocation: _ => AutoStartRefusal.None);

        Assert.Equal(AutoStartRegistration.Untrusted, await service.InspectRegistrationAsync());
    }

    [Fact]
    public async Task WithNothingRegistered_NothingIsReadBack()
    {
        var runner = new TaskStoreRunner(registered: false, xml: TaskXml(InstalledExe));
        var service = new ElevatedStartupService(
            runner, isElevated: () => false, executablePath: () => InstalledExe, userId: () => UserSid,
            registerTask: (_, _, _, _) => null, checkLocation: _ => AutoStartRefusal.UserWritableFolder);

        Assert.Equal(AutoStartRegistration.None, await service.InspectRegistrationAsync());
        Assert.DoesNotContain(runner.Calls, call => call.Arguments.Contains("/XML", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reconcile_RemovesAnUntrustedEntryWhenTheProcessIsAlreadyElevated()
    {
        var runner = new TaskStoreRunner(registered: true, xml: TaskXml(@"C:\Users\someone\NitroLite\NitroLite.exe"));
        var core = new ElevatedStartupService(
            runner, isElevated: () => true, executablePath: () => InstalledExe, userId: () => UserSid,
            registerTask: (_, _, _, _) => null, checkLocation: _ => AutoStartRefusal.UserWritableFolder);
        int repairs = 0;
        var adapter = new ElevatedAutoStartService(core, repairLegacyRunEntry: () => { repairs++; return true; });

        var registration = await adapter.ReconcileRegistrationAsync();

        Assert.Equal(AutoStartRegistration.Removed, registration);
        Assert.Contains(runner.Calls, call => call.Arguments.StartsWith("/Delete /TN", StringComparison.Ordinal));
        // Already elevated: the removal raises no prompt.
        Assert.All(runner.Calls, call => Assert.False(call.Elevate));
        Assert.Equal(1, repairs);
    }

    [Fact]
    public async Task Reconcile_ReportsAnUntrustedEntryWhenRemovingItWouldNeedAPrompt()
    {
        var runner = new TaskStoreRunner(registered: true, xml: TaskXml(@"C:\Users\someone\NitroLite\NitroLite.exe"));
        var core = new ElevatedStartupService(
            runner, isElevated: () => false, executablePath: () => InstalledExe, userId: () => UserSid,
            registerTask: (_, _, _, _) => null, checkLocation: _ => AutoStartRefusal.UserWritableFolder);
        var adapter = new ElevatedAutoStartService(core, repairLegacyRunEntry: () => true);

        var registration = await adapter.ReconcileRegistrationAsync();

        Assert.Equal(AutoStartRegistration.Untrusted, registration);
        Assert.DoesNotContain(runner.Calls, call => call.Arguments.StartsWith("/Delete", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reconcile_LeavesATrustedEntryAlone()
    {
        var runner = new TaskStoreRunner(registered: true, xml: TaskXml(InstalledExe));
        var core = new ElevatedStartupService(
            runner, isElevated: () => true, executablePath: () => InstalledExe, userId: () => UserSid,
            registerTask: (_, _, _, _) => null, checkLocation: _ => AutoStartRefusal.None);
        var adapter = new ElevatedAutoStartService(core, repairLegacyRunEntry: () => true);

        Assert.Equal(AutoStartRegistration.Trusted, await adapter.ReconcileRegistrationAsync());
        Assert.DoesNotContain(runner.Calls, call => call.Arguments.StartsWith("/Delete", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- SEC-35: scripted descriptors

    private const string UserSid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
    private const string SystemSid = "S-1-5-18";
    private const string AdministratorsSid = "S-1-5-32-544";
    private const string TrustedInstallerSid = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";
    private const string UsersSid = "S-1-5-32-545";
    private const string AuthenticatedUsersSid = "S-1-5-11";
    private const string EveryoneSid = "S-1-1-0";
    private const string InteractiveSid = "S-1-5-4";
    private const FileSystemRights GenericAll = (FileSystemRights)0x10000000;
    private const FileSystemRights GenericWrite = (FileSystemRights)0x40000000;

    private static AccessGrant Grant(string sid, FileSystemRights rights) =>
        new(sid, rights, Allow: true, InheritOnly: false);

    /// <summary>How the reason names a principal: the well-known ones by name, everybody else by SID.</summary>
    private static string PrincipalName(string sid) => sid switch
    {
        UsersSid => "Users",
        AuthenticatedUsersSid => "Authenticated Users",
        EveryoneSid => "Everyone",
        InteractiveSid => "Interactive",
        var other => other
    };

    /// <summary>
    /// <c>C:\Apps\NitroLite\NitroLite.exe</c> on a stock-looking disk: the drive root lets Authenticated Users create
    /// folders and hands modify to what is created directly under it, the folders above are the system's, and the
    /// install folder is clean unless a test adds something.
    /// </summary>
    private static ScriptedAcl CleanInstall(
        string exe,
        string? fileOwner = SystemSid,
        string? folderOwner = SystemSid,
        bool userMayChange = false,
        AccessGrant? extraOnFile = null,
        AccessGrant? extraOnFolder = null,
        AccessGrant? extraAbove = null)
    {
        string folder = Path.GetDirectoryName(exe)!;
        string above = Path.GetDirectoryName(folder)!;
        string root = Path.GetDirectoryName(above)!;

        var acl = new ScriptedAcl();
        acl.Entry(root, TrustedInstallerSid,
            Grant(TrustedInstallerSid, FileSystemRights.FullControl),
            Grant(SystemSid, FileSystemRights.FullControl),
            Grant(AdministratorsSid, FileSystemRights.FullControl),
            Grant(UsersSid, FileSystemRights.ReadAndExecute),
            new AccessGrant(AuthenticatedUsersSid, FileSystemRights.Modify, Allow: true, InheritOnly: true),
            Grant(AuthenticatedUsersSid, FileSystemRights.AppendData));
        acl.Entry(above, SystemSid,
            Grant(SystemSid, FileSystemRights.FullControl),
            Grant(AdministratorsSid, FileSystemRights.FullControl),
            Grant(TrustedInstallerSid, FileSystemRights.FullControl),
            extraAbove);
        acl.Entry(folder, folderOwner,
            Grant(SystemSid, FileSystemRights.FullControl),
            Grant(AdministratorsSid, FileSystemRights.FullControl),
            Grant(TrustedInstallerSid, FileSystemRights.FullControl),
            userMayChange ? Grant(UserSid, FileSystemRights.FullControl) : null,
            Grant(UsersSid, FileSystemRights.ReadAndExecute),
            extraOnFolder);
        acl.Entry(exe, fileOwner,
            Grant(SystemSid, FileSystemRights.FullControl),
            Grant(AdministratorsSid, FileSystemRights.FullControl),
            Grant(TrustedInstallerSid, FileSystemRights.FullControl),
            userMayChange ? Grant(UserSid, FileSystemRights.FullControl) : null,
            Grant(UsersSid, FileSystemRights.ReadAndExecute),
            extraOnFile);
        return acl;
    }

    /// <summary>A descriptor source that answers from a script, so a rule can be tested against an ACL no machine has.</summary>
    private sealed class ScriptedAcl : IAccessReader
    {
        private readonly Dictionary<string, AccessSnapshot> _paths = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _unreadable = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The tests' stand-in for the signed-in user.</summary>
        public string? CurrentUserSid { get; set; } = UserSid;

        /// <summary>Sets the descriptor of one path. Null grants are left out.</summary>
        public ScriptedAcl Entry(string path, string? owner, params AccessGrant?[] grants)
        {
            _paths[path] = new AccessSnapshot(owner, grants.Where(g => g != null).Select(g => g!.Value).ToList());
            return this;
        }

        public ScriptedAcl Unreadable(params string[] paths)
        {
            foreach (var path in paths) _unreadable.Add(path);
            return this;
        }

        public AccessSnapshot? Read(string path, bool directory) =>
            _unreadable.Contains(path) ? null : _paths.GetValueOrDefault(path);
    }

    /// <summary>A reader that fails the way a file system call can: by throwing.</summary>
    private sealed class ThrowingReader : IAccessReader
    {
        public string? CurrentUserSid => UserSid;

        public AccessSnapshot? Read(string path, bool directory) => throw new IOException("no descriptor here");
    }

    // ---------------------------------------------------------------- SEC-30: the settings page says what was refused

    [Fact]
    public async Task ARefusalForAUserWritableFolder_SaysSoOnTheSettingsPage()
    {
        // A portable build under the profile is refused for the sign-in task from this build on. The old switch knew
        // two refusals and answered anything else with "could not be changed", which sends nobody anywhere.
        var autoStart = new ScriptedAutoStart { Refusal = AutoStartRefusal.UserWritableFolder };
        using var vm = CreateViewModel(autoStart);

        await vm.InitializeAsync();
        vm.AutoStartOn = true;
        await WaitUntilAsync(() => !string.IsNullOrEmpty(vm.AutoStartStatus));

        Assert.Equal(vm.Labels.AutoStartRefusedUserWritableFolder, vm.AutoStartStatus);
        Assert.Contains("Program Files", vm.AutoStartStatus, StringComparison.Ordinal);
        // The user is not left without a way to run at sign-in: the build that asks each time is still offered.
        Assert.Contains("yönetici onayı", vm.AutoStartStatus, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEntryThisBuildDoesNotTrust_IsReportedWhileTheSwitchShowsItIsThere()
    {
        // The task still launches NitroLite with an administrator token at sign-in, so the switch does not lie about
        // it being registered; the line under it says the entry must not be relied on.
        var autoStart = new ScriptedAutoStart { Registered = AutoStartRegistration.Untrusted, Enabled = true };
        using var vm = CreateViewModel(autoStart);

        await vm.InitializeAsync();

        Assert.True(autoStart.Reconciled);
        Assert.True(vm.AutoStartOn);
        Assert.Equal(vm.Labels.AutoStartRegistrationUntrusted, vm.AutoStartStatus);
    }

    [Fact]
    public async Task AnUntrustedEntryRemovedWithoutAPrompt_IsNotReported()
    {
        // Elevated, the service deletes the entry itself. What is gone is not reported as still there.
        var autoStart = new ScriptedAutoStart { Registered = AutoStartRegistration.None, Enabled = false };
        using var vm = CreateViewModel(autoStart);

        await vm.InitializeAsync();

        Assert.True(autoStart.Reconciled);
        Assert.False(vm.AutoStartOn);
        Assert.True(string.IsNullOrEmpty(vm.AutoStartStatus));
    }

    [Fact]
    public async Task ATrustedEntry_ShowsAsPlainlyEnabled()
    {
        var autoStart = new ScriptedAutoStart { Registered = AutoStartRegistration.Trusted, Enabled = true };
        using var vm = CreateViewModel(autoStart);

        await vm.InitializeAsync();

        Assert.True(autoStart.Reconciled);
        Assert.True(vm.AutoStartOn);
        Assert.True(string.IsNullOrEmpty(vm.AutoStartStatus));
    }

    private static MainViewModel CreateViewModel(IAutoStartService autoStart) =>
        new(new AppSettings(), hardware: null, platform: null,
            Path.Combine(Path.GetTempPath(), $"nitrolite_privilege_{Guid.NewGuid():N}.json"), autoStart: autoStart);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (int i = 0; i < 200 && !condition(); i++) await Task.Delay(20);
    }

    /// <summary>A sign-in service that answers from a script and records what the window asked of it.</summary>
    private sealed class ScriptedAutoStart : IAutoStartService
    {
        public AutoStartRefusal Refusal { get; init; }
        public AutoStartRegistration Registered { get; init; } = AutoStartRegistration.None;
        public bool Enabled { get; init; }
        public bool Reconciled { get; private set; }

        public Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default) => Task.FromResult(Enabled);

        public Task<bool> EnableAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<bool> DisableAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public AutoStartRefusal LastRefusal => Refusal;

        public Task<AutoStartRegistration> ReconcileRegistrationAsync(CancellationToken cancellationToken = default)
        {
            Reconciled = true;
            return Task.FromResult(Registered);
        }
    }

    // ---------------------------------------------------------------- SEC-29 / SEC-33: the Windows folder is fixed text

    [Fact]
    public async Task TheElevatedScripts_TakeTheWindowsFolderAsFixedText_NeverFromTheEnvironment()
    {
        // These scripts run with a token the user approved for one action. A variable the same user can redefine
        // (HKCU\Environment is theirs) must not decide where that token looks for a SYSTEM service's image, or where
        // it runs a copied executable from. The unelevated process resolves the folder and writes it in as text.
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');

        string lighting = await CaptureElevatedScriptAsync(() => SystemToolsService.FixKeyboardLightingAsync());
        string services = await CaptureElevatedScriptAsync(() => SystemToolsService.FixAcerServicesAsync());
        string optimize = SystemToolsService.BuildOptimizeScript(Array.Empty<string>());
        string cleaner = MemoryCleanerService.BuildIsolatedLaunchScript(@"C:\Users\x\NitroLite\tools\WinMemoryCleaner.exe");

        foreach (string script in new[] { lighting, services, optimize, cleaner })
        {
            Assert.DoesNotContain("$env:", script, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("'" + windows + "'", script, StringComparison.OrdinalIgnoreCase);
        }

        // Each script builds on the root for what it read out of the environment before.
        Assert.Contains("Join-Path $win 'System32\\DriverStore\\FileRepository'", lighting);
        Assert.Contains("Join-Path $win 'System32\\DriverStore\\FileRepository'", services);
        Assert.Contains("Join-Path $win 'Temp'", optimize);
        Assert.Contains("Join-Path $win 'Temp'", cleaner);
    }

    [Fact]
    public async Task TheRepairScripts_PassTheChosenServiceImageThroughTheTrustedImageGate_AndWriteItQuoted()
    {
        // A path that is written into a SYSTEM service goes through the gate the undo script already used: a plain
        // path, under the driver store, to an existing Acer-signed file. And it is quoted, so a folder with a space
        // cannot be read as a shorter executable plus arguments.
        string lighting = await CaptureElevatedScriptAsync(() => SystemToolsService.FixKeyboardLightingAsync());
        string services = await CaptureElevatedScriptAsync(() => SystemToolsService.FixAcerServicesAsync());

        foreach (string script in new[] { lighting, services })
        {
            Assert.Contains("function Resolve-TrustedImage", script);
            Assert.Contains("-not (Test-AcerSigned $full)) { return $null }", script);
        }

        Assert.Contains("$lightingExe = Resolve-TrustedImage $lightingExe", lighting);
        Assert.Contains("if (-not $lightingExe) { throw", lighting);
        Assert.Contains(@"Set-ItemProperty -LiteralPath $svcKey -Name 'ImagePath' -Value ('""' + $lightingExe + '""') -Force", lighting);

        Assert.Contains("$centralExe = Resolve-TrustedImage $centralExe", services);
        Assert.Contains("$lightingExe = Resolve-TrustedImage $lightingExe", services);
        Assert.Contains(@"Set-ItemProperty -LiteralPath $agentKey -Name 'ImagePath' -Value ('""' + $centralExe + '""') -Force", services);
        Assert.Contains(@"Set-ItemProperty -LiteralPath $lightingKey -Name 'ImagePath' -Value ('""' + $lightingExe + '""') -Force", services);

        // The gate's root is the fixed driver-store folder, the same one the candidates were listed from.
        Assert.Contains(@"$trustedRoots = @($repo)", lighting);
        Assert.Contains(@"$trustedRoots = @($repo)", services);
    }

    [Fact]
    public async Task WhenTheWindowsFolderCannotBeResolved_NothingElevatedIsStarted()
    {
        // Without a root the scripts would have nothing to trust, so no prompt is raised and nothing changes.
        WindowsPaths.WindowsFolderResolver = () => "";
        try
        {
            int started = 0;
            SystemToolsService.ElevatedRunnerSeam = _ => { started++; return Task.FromResult(0); };

            var lighting = await SystemToolsService.FixKeyboardLightingAsync();
            var services = await SystemToolsService.FixAcerServicesAsync();
            var optimize = await SystemToolsService.OptimizePcAsync();

            Assert.False(lighting.Success);
            Assert.False(services.Success);
            Assert.False(optimize.Success);
            Assert.Equal(0, started);
            Assert.Throws<InvalidOperationException>(() => SystemToolsService.BuildOptimizeScript(Array.Empty<string>()));
            Assert.Throws<InvalidOperationException>(
                () => MemoryCleanerService.BuildIsolatedLaunchScript(@"C:\x\WinMemoryCleaner.exe"));
        }
        finally
        {
            WindowsPaths.WindowsFolderResolver = WindowsPaths.DefaultWindowsFolder;
            SystemToolsService.ElevatedRunnerSeam = null;
            try { File.Delete(SystemToolsService.OptimizeBackupPath); } catch { }
        }
    }

    [Fact]
    public async Task AWindowsFolderHoldingAnApostrophe_CannotEndTheTextItIsWrittenInto()
    {
        const string odd = @"C:\Win'dows";
        WindowsPaths.WindowsFolderResolver = () => odd;
        try
        {
            string script = await CaptureElevatedScriptAsync(() => SystemToolsService.FixKeyboardLightingAsync());

            // Doubled, which PowerShell reads back as one apostrophe: the string ends where the script says.
            Assert.Contains("$win = 'C:\\Win''dows'", script);
            Assert.DoesNotContain("$win = 'C:\\Win'dows'", script);
            AssertParsesAsPowerShell("fix_lighting_odd_root", script);
        }
        finally
        {
            WindowsPaths.WindowsFolderResolver = WindowsPaths.DefaultWindowsFolder;
        }
    }

    [Fact]
    public void TheCleanersIsolatedFolder_IsCheckedAgainstTheFixedRootBeforeAnythingRunsFromIt()
    {
        // The folder is created under the fixed Windows Temp folder and checked before the copy is taken: it must
        // still be under that root and must not be a link, or the tool is not run at all.
        string script = MemoryCleanerService.BuildIsolatedLaunchScript(@"C:\Users\x\NitroLite\tools\WinMemoryCleaner.exe");

        Assert.Contains("StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)", script);
        Assert.Contains("[IO.FileAttributes]::ReparsePoint", script);
        int created = script.IndexOf("[System.IO.Directory]::CreateDirectory($dir, $acl)", StringComparison.Ordinal);
        int copied = script.IndexOf("[System.IO.File]::Copy($src, $dst, $false)", StringComparison.Ordinal);
        int rootCheck = script.IndexOf("StartsWith($tempRoot", StringComparison.Ordinal);
        Assert.True(created >= 0 && copied >= 0 && rootCheck >= 0);
        Assert.InRange(rootCheck, created, copied);
    }

    private static async Task<string> CaptureElevatedScriptAsync(Func<Task> action)
    {
        string? captured = null;
        SystemToolsService.ElevatedRunnerSeam = script =>
        {
            captured = script;
            return Task.FromResult(0);
        };
        try
        {
            await action();
            Assert.NotNull(captured);
            return captured!;
        }
        finally
        {
            SystemToolsService.ElevatedRunnerSeam = null;
        }
    }

    /// <summary>Hands the script to PowerShell to parse. Nothing in it is run.</summary>
    private static void AssertParsesAsPowerShell(string name, string script)
    {
        string path = Path.Combine(Path.GetTempPath(), $"nitrolite_parse_{name}_{Guid.NewGuid():N}.ps1");
        try
        {
            File.WriteAllText(path, script);
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = WindowsPaths.WindowsPowerShell,
                Arguments = $"-NoProfile -NonInteractive -Command \"$null = [ScriptBlock]::Create((Get-Content -Raw -LiteralPath '{path}'))\"",
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = System.Diagnostics.Process.Start(psi)!;
            string stderr = process.StandardError.ReadToEndAsync().GetAwaiter().GetResult();
            process.WaitForExit();
            Assert.True(process.ExitCode == 0, $"{name} is not valid PowerShell: {stderr}");
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    // ---------------------------------------------------------------- SEC-36: the refusal line names no account

    [Theory]
    [InlineData(@"DESKTOP\caner", @"DESKTOP\caner", true)]
    [InlineData(@"desktop\CANER", @"DESKTOP\caner", true)]
    [InlineData(@"DESKTOP\other", @"DESKTOP\caner", false)]
    [InlineData(@"OTHERPC\caner", @"DESKTOP\caner", false)]
    [InlineData(null, @"DESKTOP\caner", true)]
    [InlineData(@"DESKTOP\caner", null, true)]
    [InlineData("", @"DESKTOP\caner", true)]
    public void TheWorkerRefusesAClientRunningAsAnotherAccount(string? client, string? worker, bool expected)
    {
        Assert.Equal(expected, WmiWorkerServer.IsSameAccount(client, worker));
    }

    [Fact]
    public void TheRefusalLine_SaysTheAccountsDiffer_WithoutNamingEither()
    {
        // The worker's log is scrubbed only for the name of the user the worker itself runs as, so a client's
        // account written into the line would reach the log file as it was.
        string detail = WmiWorkerServer.AccountMismatchDetail;

        Assert.Equal("the client account is not the account the worker runs as", detail);
        Assert.DoesNotContain("{", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("'", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("\\", detail, StringComparison.Ordinal);

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NitroLite.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        string source = File.ReadAllText(Path.Combine(
            dir!.FullName, "NitroLite.Windows", "Core", "Hardware", "Wmi", "WmiWorkerServer.cs"));

        // No refusal line is built from the account names any more.
        Assert.DoesNotContain("client account '{", source, StringComparison.Ordinal);
        Assert.Contains("AppLog.Warn(\"--wmi-worker connection refused\", AccountMismatchDetail);", source, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- TEST-19: the second line behind the package list

    [Fact]
    public void APackageEntryThatClimbsOutOfTheStagingFolder_IsRefusedByThePathCheckItself()
    {
        // The package list refuses every name that is not on it first, so an extraction never reaches the path
        // check through its own entries. This asks the path check directly.
        string staging = Path.Combine(Path.GetTempPath(), "NitroLite-stage-" + Guid.NewGuid().ToString("N"));

        Assert.Equal(
            Path.GetFullPath(Path.Combine(staging, "NitroLite.exe")),
            UpdateService.ResolveStagingDestination(staging, "NitroLite.exe"));
        Assert.Equal(
            Path.GetFullPath(Path.Combine(staging, "runtimes", "win-x64", "native.dll")),
            UpdateService.ResolveStagingDestination(staging, @"runtimes\win-x64\native.dll"));

        Assert.Throws<InvalidDataException>(
            () => UpdateService.ResolveStagingDestination(staging, @"..\..\Windows\System32\evil.dll"));
        Assert.Throws<InvalidDataException>(
            () => UpdateService.ResolveStagingDestination(staging, @"sub\..\..\evil.dll"));
        Assert.Throws<InvalidDataException>(
            () => UpdateService.ResolveStagingDestination(staging, @"C:\Windows\System32\evil.dll"));
        // A folder whose name merely starts with the staging folder's name is not the staging folder.
        Assert.Throws<InvalidDataException>(
            () => UpdateService.ResolveStagingDestination(staging, @"..\" + Path.GetFileName(staging) + "2\evil.dll"));

        var refused = Assert.Throws<InvalidDataException>(
            () => UpdateService.ResolveStagingDestination(staging, @"..\evil.dll"));
        Assert.Contains("escapes the staging folder", refused.Message, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- SEC-34: the slot is evidence, not a mutex

    [Fact]
    public void TheSlotDecision_IsMadeFromEvidence_NotFromTheNameExisting()
    {
        // A pipe answered from this session: a window is listening, whatever else the machine shows.
        Assert.Equal(SlotDecision.SecondInstance,
            SingleInstanceGuard.DecideSlot(new SlotEvidence(true, false, false, PipeServedInThisSession: true)));

        // Nothing could be read. Two fan loops are the worse mistake, so the doubt stays on the second-instance side.
        Assert.Equal(SlotDecision.SecondInstance,
            SingleInstanceGuard.DecideSlot(new SlotEvidence(false, false, false, PipeServedInThisSession: false)));

        // A window of this session with no pipe to ask: the elevated auto-start window, whose pipe refuses a normal
        // launch. The process list is what covers the blind spot the pipe has there.
        Assert.Equal(SlotDecision.SecondInstance,
            SingleInstanceGuard.DecideSlot(new SlotEvidence(true, true, false, PipeServedInThisSession: null)));

        // Only another user's session has one: the per-session name is free, so a window may appear without the fans.
        Assert.Equal(SlotDecision.OtherSession,
            SingleInstanceGuard.DecideSlot(new SlotEvidence(true, false, true, PipeServedInThisSession: false)));

        // Nothing of ours anywhere: this launch owns the slot. An unanswered pipe does not change that, because an
        // elevated copy of this session would have been in the process list.
        Assert.Equal(SlotDecision.FirstInstance,
            SingleInstanceGuard.DecideSlot(new SlotEvidence(true, false, false, PipeServedInThisSession: false)));
        Assert.Equal(SlotDecision.FirstInstance,
            SingleInstanceGuard.DecideSlot(new SlotEvidence(true, false, false, PipeServedInThisSession: null)));
    }

    [Fact]
    public void ANameLeftBehindByACrashedCopy_IsTakenOver_AndTheWindowAppears()
    {
        // A mutex whose owner died while something still held a handle: the name exists, nobody holds it, and no
        // NitroLite runs. The old rule answered "second copy" for any name that existed, and this launch exited
        // without ever showing a window.
        string machineWide = NewMutexName();

        using var machine = new ScriptedSingleInstance();
        machine.Exists(machineWide);

        using var guard = SingleInstanceGuard.Acquire(machineWide, NewMutexName(), NewPipeName(), machine);

        Assert.True(guard.IsFirstInstance);
        Assert.True(guard.OwnsMachineWide);
    }

    [Fact]
    public void ANameHeldByAnotherProgram_IsDoubt_AndDoubtStaysOnTheSecondInstanceSide()
    {
        // A name that exists but that nobody holds is taken over (the test above). A name that is HELD is a different
        // answer: a mutex is released only when its owning thread ends, so a held name is a live owner, and the process
        // list may simply have been read a moment before that owner appeared. Starting anyway would be a second fan
        // loop on the same fans, so this stays on the second-instance side.
        //
        // Accepted limit (SEC-34, reported as KISMEN): a program that holds a mutex of this name — not one that merely
        // created and dropped it — still decides when this launch starts. Nothing waits on it (the takeover uses a
        // zero timeout), but the name stays with the holder, so this copy ends up on the second-instance side and no
        // window appears until the holder lets go: a click the user repeats. The limit is kept on purpose. Forcing the
        // name away from a live owner is not something a process can do, and answering "the holder is probably not one
        // of us, start anyway" is exactly the guess that ends in two fan loops when the holder is an elevated copy
        // whose command line could not be read. This test pins the accepted behaviour.
        string machineWide = NewMutexName();
        string session = NewMutexName();

        using var held = new HeldMutex(machineWide);

        using var machine = new ScriptedSingleInstance();
        machine.HeldElsewhere(machineWide);
        machine.Free(session);

        using var guard = SingleInstanceGuard.Acquire(machineWide, session, NewPipeName(), machine);

        Assert.False(guard.IsFirstInstance);
        // The per-session name was not taken: one live owner is enough of an answer.
        Assert.Equal(new[] { machineWide }, machine.NamesAsked);
    }

    [Fact]
    public void ARefusedName_WithNothingOfOursRunning_RunsAsTheMachineOwner()
    {
        // The name exists and this process may not open it, yet no NitroLite runs: the naming itself is hostile or
        // stale. The window still has to appear, and this copy is the only one on the machine, so it may write. The old
        // rule assumed every refusal was another user's session and started without the hardware for no reason.
        string machineWide = NewMutexName();
        string session = NewMutexName();

        using var machine = new ScriptedSingleInstance { Pipe = PipeProbe.Denied };
        machine.Refuses(machineWide);
        machine.Free(session);

        using var guard = SingleInstanceGuard.Acquire(machineWide, session, NewPipeName(), machine);

        Assert.True(guard.IsFirstInstance);
        Assert.True(guard.OwnsMachineWide);
    }

    [Fact]
    public void ARefusedName_WithACopyInAnotherSession_RunsWithoutTheHardware()
    {
        // Fast user switching: the other session's copy owns the fans, so this one shows a window and leaves them be.
        string machineWide = NewMutexName();
        string session = NewMutexName();

        using var machine = new ScriptedSingleInstance();
        machine.Refuses(machineWide);
        machine.Free(session);
        machine.Processes.Add(new SingleInstanceGuard.SessionProcess(9002, machine.SelfSessionId + 1, null));

        using var guard = SingleInstanceGuard.Acquire(machineWide, session, NewPipeName(), machine);

        Assert.True(guard.IsFirstInstance);
        Assert.False(guard.OwnsMachineWide);
    }

    // ---------------------------------------------------------------- R3-3: the two names the product ships under

    [Theory]
    [InlineData("NitroLite.exe", true)]
    [InlineData("NitroLite.Desktop.exe", true)]
    [InlineData("nitrolite.desktop.EXE", true)]
    [InlineData("NitroLite.Helper.exe", true)]
    [InlineData("NotNitroLite.exe", false)]
    [InlineData("NitroLite.dll", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void EveryNameTheProductShipsUnder_IsOurs_AndNothingElseIs(string? name, bool ours)
    {
        // The published build and a development build run under different names, and a filter written around this
        // copy's own file name hid the other one from the decision.
        Assert.Equal(ours, SingleInstanceGuard.IsOurExecutableName(name));
    }

    [Fact]
    public void TheProcessQuery_KeepsTheOtherName_AndLeavesOurOwnProcessOut()
    {
        var rows = new[]
        {
            new SingleInstanceGuard.ProcessRow(4242, 4199, 1, "NitroLite.Desktop.exe", @"C:\dev\NitroLite.Desktop.exe"),
            new SingleInstanceGuard.ProcessRow(5001, 1, 2, "NitroLite.exe", @"C:\Program Files\NitroLite\NitroLite.exe"),
            new SingleInstanceGuard.ProcessRow(5002, 1, 1, "notepad.exe", @"C:\Windows\notepad.exe")
        };

        var snapshot = SingleInstanceGuard.ToSnapshot(rows, selfId: 4242);

        // Our own process is not a competitor, but its parent id is still the launcher to exclude.
        Assert.Equal(4199, snapshot.ParentId);
        Assert.NotNull(snapshot.Processes);
        Assert.Single(snapshot.Processes!);
        Assert.Equal(5001, snapshot.Processes![0].Id);
        Assert.Equal(2, snapshot.Processes![0].SessionId);
    }

    [Fact]
    public void WithBothNamesOnTheMachine_ASecondCopyDoesNotTakeTheMachineWideSlot()
    {
        // The regression: the published copy holds the machine-wide name in another session while this development
        // copy starts. The list filtered on this copy's own name looked empty, the refusal read as "nothing of ours is
        // running", and this copy took the machine-wide slot — two fan loops on the same EC.
        string machineWide = NewMutexName();
        string session = NewMutexName();

        using var machine = new ScriptedSingleInstance();
        machine.Refuses(machineWide);
        machine.Free(session);
        machine.Snapshot = SingleInstanceGuard.ToSnapshot(new[]
        {
            new SingleInstanceGuard.ProcessRow(machine.SelfId, 4199, machine.SelfSessionId,
                "NitroLite.Desktop.exe", @"C:\dev\NitroLite.Desktop.exe"),
            new SingleInstanceGuard.ProcessRow(5001, 1, machine.SelfSessionId + 1, "NitroLite.exe",
                @"C:\Program Files\NitroLite\NitroLite.exe")
        }, machine.SelfId);

        using var guard = SingleInstanceGuard.Acquire(machineWide, session, NewPipeName(), machine);

        Assert.True(guard.IsFirstInstance);
        Assert.False(guard.OwnsMachineWide);
    }

    [Fact]
    public void AnUnreadableProcessList_StaysOnTheSecondInstanceSide()
    {
        string machineWide = NewMutexName();
        string pipe = NewPipeName();

        using var machine = new ScriptedSingleInstance { ProcessesUnreadable = true };
        machine.Exists(machineWide);

        using var guard = SingleInstanceGuard.Acquire(machineWide, NewMutexName(), pipe, machine);
        Assert.False(guard.IsFirstInstance);

        // The one-shot commands ask the same question and must answer it the same safe way.
        Assert.True(SingleInstanceGuard.IsAnotherInstanceRunning(pipe, machine));
    }

    [Fact]
    public void TheQuestionTheOneShotCommandsAsk_IsAnsweredFromEvidence()
    {
        using var empty = new ScriptedSingleInstance();
        Assert.False(SingleInstanceGuard.IsAnotherInstanceRunning(NewPipeName(), empty));

        using var window = new ScriptedSingleInstance();
        window.Processes.Add(new SingleInstanceGuard.SessionProcess(9001, window.SelfSessionId, null));
        Assert.True(SingleInstanceGuard.IsAnotherInstanceRunning(NewPipeName(), window));

        // The elevated helper holds no slot, so it is not "a NitroLite already running".
        using var helper = new ScriptedSingleInstance();
        helper.Processes.Add(new SingleInstanceGuard.SessionProcess(
            9002, helper.SelfSessionId, "NitroLite.Desktop.exe --wmi-worker"));
        Assert.False(SingleInstanceGuard.IsAnotherInstanceRunning(NewPipeName(), helper));

        // The shim that started this copy carries the same name and waits for its child.
        using var shim = new ScriptedSingleInstance { ParentId = 9003 };
        shim.Processes.Add(new SingleInstanceGuard.SessionProcess(9003, shim.SelfSessionId, "NitroLite.Desktop.exe"));
        Assert.False(SingleInstanceGuard.IsAnotherInstanceRunning(NewPipeName(), shim));
    }

    [Fact]
    public void ThePipeProbe_NamesTheProcessThatServesIt()
    {
        Assert.Equal(PipeProbe.None, WindowsSingleInstancePlatform.Instance.ProbePipe(NewPipeName()));

        string served = NewPipeName();
        using var server = new NamedPipeServerStream(
            served, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

        var probe = WindowsSingleInstancePlatform.Instance.ProbePipe(served);

        // The probe opens the pipe as a client and closes it without writing a byte, so the listening copy learns
        // nothing it would act on: a probe is not a free "bring the window forward".
        Assert.True(probe.Exists);
        Assert.False(probe.Refused);
        Assert.Equal(Environment.ProcessId, probe.ProcessId);
    }

    [Fact]
    public async Task TheWindowThatListens_ComesForwardOnOneSignal()
    {
        string machineWide = NewMutexName();
        string pipe = NewPipeName();

        using var machine = new ScriptedSingleInstance();
        machine.Free(machineWide);

        using var guard = SingleInstanceGuard.Acquire(machineWide, NewMutexName(), pipe, machine);
        Assert.True(guard.IsFirstInstance);

        var raised = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int count = 0;
        guard.ActivationRequested += () =>
        {
            Interlocked.Increment(ref count);
            raised.TrySetResult();
        };

        // The listener has to be on the pipe the guard acquired under, not on the shipping name.
        guard.Listen();

        Assert.True(SingleInstanceGuard.TrySignalThroughPipe(pipe));

        await raised.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, Volatile.Read(ref count));
    }

    [Fact]
    public void TheSignalPath_FallsBackToTheWakeFileWhenNobodyListens()
    {
        // The elevated copy's pipe refuses a normal launch, so the wake file is the path that still reaches it. The
        // signal reports success only when one of the two worked.
        Assert.True(SingleInstanceGuard.SignalExistingInstance(NewPipeName()));
        Assert.NotNull(SingleInstanceGuard.PendingWakeRequest(0));
    }

    private static string NewMutexName() => "NitroLiteTest_" + Guid.NewGuid().ToString("N");

    private static string NewPipeName() => "NitroLite.Test." + Guid.NewGuid().ToString("N");

    // ---------------------------------------------------------------- helpers

    private static FileSystemAccessRule ModifyGrant(string sid, FileSystemRights rights = FileSystemRights.Modify) =>
        new(new SecurityIdentifier(sid), rights, AccessControlType.Allow);

    private static readonly string ProgramData =
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

    /// <summary>A path that exists on no test machine; used only where the location gate is answered with a script.</summary>
    private const string InstalledExe = @"C:\Program Files\NitroLite\NitroLite.exe";

    /// <summary>Modify for Everybody (S-1-1-0): a right held by every account, signed-in or not.</summary>
    private static readonly FileSystemAccessRule EveryoneModify =
        new(new SecurityIdentifier(WellKnownSidType.WorldSid, null), FileSystemRights.Modify, AccessControlType.Allow);

    /// <summary>The definition <c>schtasks /Query /XML</c> would print for a task launching <paramref name="command"/>.</summary>
    private static string TaskXml(string command) => ElevatedStartupService.BuildTaskXml(command, "--autostart", UserSid);

    /// <summary>
    /// Stands in for the Task Scheduler: answers the two queries and the deletion from a script and records every
    /// call, so a test never reaches the real task store.
    /// </summary>
    private sealed class TaskStoreRunner : IProcessRunner
    {
        private readonly bool _registered;
        private readonly string? _xml;

        public TaskStoreRunner(bool registered, string? xml)
        {
            _registered = registered;
            _xml = xml;
        }

        public List<(string Arguments, bool Elevate)> Calls { get; } = new();

        public Task<ProcessRunResult> RunAsync(
            string fileName, string arguments, bool elevate, CancellationToken cancellationToken = default)
        {
            Assert.Equal("schtasks.exe", fileName);
            Calls.Add((arguments, elevate));

            if (arguments.Contains("/XML", StringComparison.Ordinal))
            {
                return Task.FromResult(_xml == null
                    ? new ProcessRunResult(1, "", "ERROR: Access is denied.", Started: true)
                    : new ProcessRunResult(0, _xml, "", Started: true));
            }

            if (arguments.StartsWith("/Query", StringComparison.Ordinal) && !_registered)
            {
                return Task.FromResult(new ProcessRunResult(1, "", "ERROR: The system cannot find the file specified.", Started: true));
            }

            return Task.FromResult(new ProcessRunResult(0, "", "", Started: true));
        }
    }

    /// <summary>
    /// A real executable under <paramref name="root"/>, with optional extra rules on the file or on its folder.
    /// </summary>
    private static ExecutableFixture CreateExecutable(string root, FileSystemAccessRule? grant = null, bool grantOnFolder = false)
    {
        string top = Path.Combine(root, "NitroLiteTrustTest-" + Guid.NewGuid().ToString("N"));
        string folder = Path.Combine(top, "app");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "NitroLite.exe");
        File.WriteAllText(path, "MZ");

        if (grant != null)
        {
            if (grantOnFolder)
            {
                var security = new DirectoryInfo(folder).GetAccessControl(AccessControlSections.Access);
                security.AddAccessRule(grant);
                new DirectoryInfo(folder).SetAccessControl(security);
            }
            else
            {
                var security = new FileInfo(path).GetAccessControl(AccessControlSections.Access);
                security.AddAccessRule(grant);
                new FileInfo(path).SetAccessControl(security);
            }
        }

        return new ExecutableFixture(top, path);
    }

    private sealed class ExecutableFixture : IDisposable
    {
        public ExecutableFixture(string root, string path)
        {
            Path = path;
            Root = root;
        }

        public string Path { get; }
        private string Root { get; }

        public void Dispose()
        {
            try { File.Delete(Path); } catch { }
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }
}

/// <summary>
/// A machine described by a test for the single-instance decision: real mutexes under the test's own names, and a
/// process list and a pipe answer the test writes. Nothing here touches the machine's real slot or the copy that may
/// be running on it.
/// </summary>
internal sealed class ScriptedSingleInstance : ISingleInstancePlatform, IDisposable
{
    private readonly Dictionary<string, Func<(Mutex Mutex, bool CreatedNew)>> _names = new(StringComparer.Ordinal);
    private readonly List<Mutex> _handles = new();

    public int SelfId { get; } = 4242;

    public int SelfSessionId { get; } = 1;

    public string ProcessName { get; } = "NitroLite.Desktop";

    /// <summary>What the process list holds. Empty means "nothing of ours is running".</summary>
    public List<SingleInstanceGuard.SessionProcess> Processes { get; } = new();

    /// <summary>True when the process list cannot be read at all, which the decision has to fail closed on.</summary>
    public bool ProcessesUnreadable { get; set; }

    /// <summary>The answer to the pipe probe.</summary>
    public PipeProbe Pipe { get; set; } = PipeProbe.None;

    /// <summary>This process's parent, which the decision excludes as a launcher.</summary>
    public int ParentId { get; set; }

    /// <summary>
    /// A whole answer for <see cref="ReadProcesses"/>, for a test that wants the query's own filter
    /// (<see cref="SingleInstanceGuard.ToSnapshot"/>) in the path instead of a hand-written list.
    /// </summary>
    public ProcessSnapshot? Snapshot { get; set; }

    /// <summary>The mutex names asked for, in order.</summary>
    public List<string> NamesAsked { get; } = new();

    /// <summary>The name does not exist: a real mutex is created and owned by this thread, as a first launch would.</summary>
    public ScriptedSingleInstance Free(string name)
    {
        _names[name] = () =>
        {
            var mutex = new Mutex(initiallyOwned: true, name);
            _handles.Add(mutex);
            return (mutex, true);
        };
        return this;
    }

    /// <summary>The name exists and nobody holds it: the kernel object a crashed copy leaves behind.</summary>
    public ScriptedSingleInstance Exists(string name)
    {
        _names[name] = () =>
        {
            var mutex = new Mutex(initiallyOwned: false, name);
            _handles.Add(mutex);
            return (mutex, false);
        };
        return this;
    }

    /// <summary>The name exists and a thread somewhere else holds it, which this process may still open.</summary>
    public ScriptedSingleInstance HeldElsewhere(string name)
    {
        _names[name] = () =>
        {
            var mutex = Mutex.OpenExisting(name);
            _handles.Add(mutex);
            return (mutex, false);
        };
        return this;
    }

    /// <summary>The name exists and this process may not open it: an elevated owner, or another user's session.</summary>
    public ScriptedSingleInstance Refuses(string name)
    {
        _names[name] = () => throw new UnauthorizedAccessException(name);
        return this;
    }

    public (Mutex Mutex, bool CreatedNew) OpenMutex(string name)
    {
        NamesAsked.Add(name);
        return _names.TryGetValue(name, out var answer)
            ? answer()
            : throw new InvalidOperationException("The test did not script the mutex name " + name);
    }

    public ProcessSnapshot ReadProcesses() =>
        Snapshot ?? new ProcessSnapshot(ProcessesUnreadable ? null : Processes.ToList(), ParentId);

    public PipeProbe ProbePipe(string pipeName) => Pipe;

    public void Dispose()
    {
        foreach (var mutex in _handles) mutex.Dispose();
        _handles.Clear();
    }
}

/// <summary>
/// A mutex of one name that a thread other than the test's holds, standing in for a program that took NitroLite's
/// name. A mutex is recursive, so this cannot be faked on the test's own thread.
/// </summary>
internal sealed class HeldMutex : IDisposable
{
    private readonly Mutex _mutex;
    private readonly ManualResetEventSlim _held = new(false);
    private readonly ManualResetEventSlim _stop = new(false);
    private readonly Thread _thread;

    public HeldMutex(string name)
    {
        _mutex = new Mutex(initiallyOwned: false, name);

        _thread = new Thread(() =>
        {
            _mutex.WaitOne();
            _held.Set();
            _stop.Wait(TimeSpan.FromSeconds(30));
            _mutex.ReleaseMutex();
        })
        {
            IsBackground = true,
            Name = "holding " + name
        };

        _thread.Start();
        Assert.True(_held.Wait(TimeSpan.FromSeconds(10)));
    }

    public void Dispose()
    {
        _stop.Set();
        _thread.Join(TimeSpan.FromSeconds(10));
        _mutex.Dispose();
        _held.Dispose();
        _stop.Dispose();
    }
}
