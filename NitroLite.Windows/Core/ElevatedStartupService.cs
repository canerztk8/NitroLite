using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;

namespace NitroLite.Core;

/// <summary>How an elevated-auto-start change ended.</summary>
public enum ElevatedStartupOutcome
{
    /// <summary>The scheduled task or the Run entry now matches what was asked for.</summary>
    Applied = 0,

    /// <summary>The user said No to the elevation prompt. Nothing was changed.</summary>
    Cancelled = 1,

    /// <summary>Windows refused, or the command failed. Nothing was changed.</summary>
    Failed = 2
}

/// <summary>The result of one change, with the reason when it did not apply.</summary>
public sealed record ElevatedStartupResult(ElevatedStartupOutcome Outcome, string? Detail)
{
    public bool Applied => Outcome == ElevatedStartupOutcome.Applied;

    public static ElevatedStartupResult Applied_() => new(ElevatedStartupOutcome.Applied, null);
    public static ElevatedStartupResult Cancelled(string? detail = null) => new(ElevatedStartupOutcome.Cancelled, detail);
    public static ElevatedStartupResult Failed(string? detail = null) => new(ElevatedStartupOutcome.Failed, detail);
}

/// <summary>
/// Optional elevated auto-start through Windows Task Scheduler.
/// <para>
/// The window is <c>asInvoker</c> and stays that way. On a machine where Acer's services have been removed, the
/// direct-WMI backend needs an elevated helper, and without this the user would answer a UAC prompt at the start of
/// every session. A scheduled task with <c>RunLevel HighestAvailable</c> starts NitroLite with the elevated token
/// once, at logon, so the helper inherits it and no prompt appears.
/// </para>
/// <para>
/// It is off by default and costs one UAC prompt when it is turned on and one when it is turned off. That is the
/// whole trade: two prompts ever, instead of one per session.
/// </para>
/// <para>
/// The task is registered from an XML file rather than from <c>schtasks</c> flags because three of the defaults are
/// wrong for a tray application: Windows would kill it after 72 hours (<c>ExecutionTimeLimit</c>), refuse to start it
/// on battery, and stop it when the machine unplugs. All three are turned off in the template below.
/// </para>
/// </summary>
public sealed class ElevatedStartupService
{
    /// <summary>The scheduled task's name. Fixed, so a second install replaces the first instead of adding one.</summary>
    public const string TaskName = "NitroLite_ElevatedStartup";

    /// <summary><c>ERROR_CANCELLED</c>: the user clicked No on the UAC prompt.</summary>
    public const int ErrorCancelled = 1223;

    /// <summary>The flags the task passes, matching what the standard Run entry uses.</summary>
    public const string AutostartFlag = "--autostart";

    /// <summary>
    /// The executable the task must launch. The published package ships the Avalonia front end under this name, which
    /// is deliberately the name the retired WPF build used: the in-place updater swaps <c>NitroLite.exe</c> and nothing
    /// else, so a package that renamed the binary would leave every existing user unable to update, and every task the
    /// old build registered pointing at a file that no longer exists.
    /// </summary>
    public const string ExpectedExecutableName = "NitroLite.exe";

    /// <summary>
    /// The name the project builds under. A development build is <c>NitroLite.Desktop.exe</c> and is accepted so the
    /// feature can be exercised without a package; the release script renames the binary before zipping it.
    /// </summary>
    public const string DevelopmentExecutableName = "NitroLite.Desktop.exe";

    /// <summary>True when <paramref name="path"/> is a NitroLite front end, packaged or from a development build.</summary>
    public static bool IsDesktopExecutable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var name = Path.GetFileName(Unquote(path));
        return string.Equals(name, ExpectedExecutableName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, DevelopmentExecutableName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Strips the quotes the task engine's <c>&lt;Command&gt;</c> element carries. <see cref="BuildTaskXml"/> quotes a
    /// path with a space in it, so the value read back out of a registered task is <c>"C:\…\NitroLite.exe"</c> and
    /// <see cref="Path.GetFileName(string)"/> would answer <c>NitroLite.exe"</c> — a name that matches nothing.
    /// </summary>
    private static string Unquote(string path) => path.Trim().Trim('"');

    private readonly IProcessRunner _runner;
    private readonly Func<bool> _isElevated;
    private readonly Func<string?> _executablePath;
    private readonly Func<string?> _userId;
    private readonly Func<string> _tempFilePath;
    private readonly Func<string, string, string, string, string?> _registerTask;
    private readonly Func<string, AutoStartRefusal> _checkLocation;
    private readonly Func<string, bool> _plainFallbackTrusted;

    /// <summary>
    /// Every dependency is injectable so the XML, the mutual exclusion and the cancelled prompt can be tested without
    /// registering a real task, reading the real registry or raising a real UAC prompt.
    /// </summary>
    /// <param name="registerTask">
    /// Registers the task from memory through the Task Scheduler COM API. Takes the task name, the executable, its
    /// arguments and the user SID; returns null on success and the reason on failure. The default is
    /// <see cref="TryRegisterWithCom"/>; the tests inject a stub so a run never touches the real Task Scheduler.
    /// </param>
    /// <param name="checkLocation">
    /// Decides whether the executable may be registered where it sits: <see cref="AutoStartRefusal.None"/> when it
    /// may, otherwise the reason. The default is <see cref="CheckLocation"/>, which reads the real permissions of the
    /// file and of every folder above it; the tests inject an answer so a case about another gate can name a path
    /// that does not exist.
    /// </param>
    public ElevatedStartupService(
        IProcessRunner? runner = null,
        Func<bool>? isElevated = null,
        Func<string?>? executablePath = null,
        Func<string?>? userId = null,
        Func<string>? tempFilePath = null,
        Func<string, string, string, string, string?>? registerTask = null,
        Func<string, AutoStartRefusal>? checkLocation = null,
        Func<string, bool>? plainFallbackTrusted = null)
    {
        _runner = runner ?? new ProcessRunner();
        _isElevated = isElevated ?? MemoryCleanerService.IsRunningAsAdministrator;
        _executablePath = executablePath ?? (() => Environment.ProcessPath);
        _userId = userId ?? CurrentUserSid;
        _tempFilePath = tempFilePath ?? (() => Path.Combine(Path.GetTempPath(), $"nitrolite-task-{Guid.NewGuid():N}.xml"));
        _registerTask = registerTask ?? TryRegisterWithCom;
        _checkLocation = checkLocation ?? CheckLocation;
        _plainFallbackTrusted = plainFallbackTrusted ?? (path => DirectoryTrust.IsExecutableTrusted(path));
    }

    /// <summary>True when this process already holds an administrator token, so a change raises no prompt.</summary>
    public bool IsElevated => _isElevated();

    /// <summary>The current user's SID, which is what the task's principal and logon trigger are keyed on.</summary>
    public static string? CurrentUserSid()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User?.Value;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Removes the standard <c>HKCU\...\Run</c> entry. Set by the window, which owns the debloat service. Null leaves
    /// the Run key alone, which is what the tests use.
    /// </summary>
    public Func<bool>? RemoveStandardAutoStart { get; set; }

    /// <summary>Writes the standard <c>HKCU\...\Run</c> entry. Takes the "start minimized" flag.</summary>
    public Func<bool, bool>? SetStandardAutoStart { get; set; }

    /// <summary>True when the standard <c>HKCU\...\Run</c> entry exists.</summary>
    public Func<bool>? IsStandardAutoStartEnabled { get; set; }

    /// <summary>Why the last change failed, for the log and the settings row.</summary>
    public string LastError { get; private set; } = "";

    /// <summary>Set when the last change was refused because of where the executable sits; None otherwise.</summary>
    public AutoStartRefusal LastRefusal { get; private set; }

    /// <summary>
    /// The task's arguments, matching <see cref="DebloatService.BuildAutoStartCommand"/> so the two registrations
    /// start the application the same way.
    /// </summary>
    public static string BuildTaskArguments(bool startMinimized) =>
        startMinimized ? $"{AutostartFlag} --minimized" : AutostartFlag;

    /// <summary>
    /// True when <paramref name="exePath"/> sits somewhere a program is not installed: the temp folders, or the
    /// user's Downloads folder.
    /// <para>
    /// A task registered against such a path starts whatever is at that path at logon, with the highest available
    /// token. The file that was checked when the task was created is not the file that runs months later, and a
    /// folder the user unpacks archives into is exactly where a replacement would be waiting. The check is the one
    /// <see cref="DebloatService.IsTemporaryLocation"/> already performs, extended with Downloads because that is
    /// where a portable build is most often tried from.
    /// </para>
    /// </summary>
    public static bool IsUnsafeAutostartLocation(string? exePath, IEnumerable<string>? extraRoots = null)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;

        var roots = new List<string>
        {
            Path.GetTempPath(),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp")
        };

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile)) roots.Add(Path.Combine(profile, "Downloads"));
        if (extraRoots != null) roots.AddRange(extraRoots);

        return DebloatService.IsTemporaryLocation(exePath, roots);
    }

    /// <summary>
    /// Registers the task through the Task Scheduler COM API, so the definition never touches the disk. Returns null
    /// on success and the reason on failure; the caller falls back to <c>schtasks</c>.
    /// </summary>
    /// <remarks>
    /// This only works when the process already holds an administrator token: registering a task that runs at
    /// <c>HighestAvailable</c> is itself a privileged operation, and COM has no way to raise a prompt for it. That is
    /// why the UAC path still uses <c>schtasks</c> — the alternative would be a second elevated helper that accepts a
    /// task definition over a pipe, which is a larger privileged surface than the file it replaces.
    /// </remarks>
    public static string? TryRegisterWithCom(string taskName, string executablePath, string arguments, string userId)
    {
        object? serviceObject = null;
        try
        {
            var comType = Type.GetTypeFromProgID("Schedule.Service");
            if (comType == null) return "the Task Scheduler COM server is not registered";

            serviceObject = Activator.CreateInstance(comType);
            if (serviceObject == null) return "the Task Scheduler COM server could not be created";

            // Late-bound on purpose, not `dynamic`: see ComLateBinding for what `dynamic` does in the trimmed package.
            ComLateBinding.Call(serviceObject, "Connect");

            object folder = ComLateBinding.Call(serviceObject, "GetFolder", "\\")!;
            object definition = BuildComDefinition(serviceObject, executablePath, arguments, userId);

            // 6 = TASK_CREATE_OR_UPDATE, 3 = TASK_LOGON_INTERACTIVE_TOKEN.
            ComLateBinding.Call(folder, "RegisterTaskDefinition", taskName, definition, 6, userId, null, 3);
            return null;
        }
        catch (Exception ex)
        {
            if (ex is System.Reflection.TargetInvocationException { InnerException: { } inner }) ex = inner;
            return $"{ex.GetType().Name}: {ex.Message}";
        }
        finally
        {
            if (serviceObject != null)
            {
                try { Marshal.FinalReleaseComObject(serviceObject); } catch { /* already released */ }
            }
        }
    }

    /// <summary>Fills in a new task definition on a connected Task Scheduler. Registers nothing.</summary>
    internal static object BuildComDefinition(object service, string executablePath, string arguments, string userId)
    {
        object definition = ComLateBinding.Call(service, "NewTask", 0)!; // TASK_CREATE

        object info = ComLateBinding.Get(definition, "RegistrationInfo");
        ComLateBinding.Set(info, "Author", "NitroLite");
        ComLateBinding.Set(info, "Description", "NitroLite elevated auto-start (optional)");

        object principal = ComLateBinding.Get(definition, "Principal");
        ComLateBinding.Set(principal, "UserId", userId);
        ComLateBinding.Set(principal, "LogonType", 3); // TASK_LOGON_INTERACTIVE_TOKEN
        ComLateBinding.Set(principal, "RunLevel", 1);  // TASK_RUNLEVEL_HIGHEST

        object trigger = ComLateBinding.Call(ComLateBinding.Get(definition, "Triggers"), "Create", 9)!; // TASK_TRIGGER_LOGON
        ComLateBinding.Set(trigger, "UserId", userId);
        ComLateBinding.Set(trigger, "Enabled", true);

        object settings = ComLateBinding.Get(definition, "Settings");
        ComLateBinding.Set(settings, "MultipleInstances", 2); // TASK_INSTANCES_IGNORE_NEW
        ComLateBinding.Set(settings, "DisallowStartIfOnBatteries", false);
        ComLateBinding.Set(settings, "StopIfGoingOnBatteries", false);
        ComLateBinding.Set(settings, "AllowHardTerminate", true);
        ComLateBinding.Set(settings, "StartWhenAvailable", false);
        ComLateBinding.Set(settings, "RunOnlyIfNetworkAvailable", false);
        ComLateBinding.Set(settings, "AllowDemandStart", true);
        ComLateBinding.Set(settings, "Enabled", true);
        ComLateBinding.Set(settings, "Hidden", false);
        ComLateBinding.Set(settings, "RunOnlyIfIdle", false);
        ComLateBinding.Set(settings, "WakeToRun", false);
        // PT0S is "no limit". Without it Windows terminates the task after 72 hours of runtime.
        ComLateBinding.Set(settings, "ExecutionTimeLimit", "PT0S");
        ComLateBinding.Set(settings, "Priority", 7);
        object idle = ComLateBinding.Get(settings, "IdleSettings");
        ComLateBinding.Set(idle, "StopOnIdleEnd", false);
        ComLateBinding.Set(idle, "RestartOnIdle", false);

        object action = ComLateBinding.Call(ComLateBinding.Get(definition, "Actions"), "Create", 0)!; // TASK_ACTION_EXEC
        ComLateBinding.Set(action, "Path", executablePath);
        ComLateBinding.Set(action, "Arguments", arguments);
        return definition;
    }

    /// <summary>
    /// The task definition. Pure, so the three Windows defaults that would break a tray application can be asserted
    /// in a unit test: no execution time limit, start on battery, keep running when unplugged.
    /// </summary>
    public static string BuildTaskXml(string executablePath, string arguments, string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        // The command is quoted because a path with a space would otherwise be split by the task engine.
        string command = executablePath.StartsWith('"') ? executablePath : $"\"{executablePath}\"";

        var xml = new StringBuilder();
        xml.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-16\"?>");
        xml.AppendLine("<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">");
        xml.AppendLine("  <RegistrationInfo>");
        xml.AppendLine("    <Author>NitroLite</Author>");
        xml.AppendLine("    <Description>NitroLite elevated auto-start (optional)</Description>");
        xml.AppendLine($"    <URI>\\{TaskName}</URI>");
        xml.AppendLine("  </RegistrationInfo>");
        xml.AppendLine("  <Triggers>");
        xml.AppendLine("    <LogonTrigger>");
        xml.AppendLine("      <Enabled>true</Enabled>");
        xml.AppendLine($"      <UserId>{Escape(userId)}</UserId>");
        xml.AppendLine("    </LogonTrigger>");
        xml.AppendLine("  </Triggers>");
        xml.AppendLine("  <Principals>");
        xml.AppendLine("    <Principal id=\"Author\">");
        xml.AppendLine($"      <UserId>{Escape(userId)}</UserId>");
        xml.AppendLine("      <LogonType>InteractiveToken</LogonType>");
        xml.AppendLine("      <RunLevel>HighestAvailable</RunLevel>");
        xml.AppendLine("    </Principal>");
        xml.AppendLine("  </Principals>");
        xml.AppendLine("  <Settings>");
        xml.AppendLine("    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>");
        xml.AppendLine("    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>");
        xml.AppendLine("    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>");
        xml.AppendLine("    <AllowHardTerminate>true</AllowHardTerminate>");
        xml.AppendLine("    <StartWhenAvailable>false</StartWhenAvailable>");
        xml.AppendLine("    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>");
        xml.AppendLine("    <IdleSettings>");
        xml.AppendLine("      <StopOnIdleEnd>false</StopOnIdleEnd>");
        xml.AppendLine("      <RestartOnIdle>false</RestartOnIdle>");
        xml.AppendLine("    </IdleSettings>");
        xml.AppendLine("    <AllowStartOnDemand>true</AllowStartOnDemand>");
        xml.AppendLine("    <Enabled>true</Enabled>");
        xml.AppendLine("    <Hidden>false</Hidden>");
        xml.AppendLine("    <RunOnlyIfIdle>false</RunOnlyIfIdle>");
        xml.AppendLine("    <WakeToRun>false</WakeToRun>");
        // PT0S is "no limit". Without it Windows terminates the task after 72 hours of runtime.
        xml.AppendLine("    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>");
        xml.AppendLine("    <Priority>7</Priority>");
        xml.AppendLine("  </Settings>");
        xml.AppendLine("  <Actions Context=\"Author\">");
        xml.AppendLine("    <Exec>");
        xml.AppendLine($"      <Command>{Escape(command)}</Command>");
        xml.AppendLine($"      <Arguments>{Escape(arguments)}</Arguments>");
        xml.AppendLine("    </Exec>");
        xml.AppendLine("  </Actions>");
        xml.AppendLine("</Task>");
        return xml.ToString();
    }

    private static string Escape(string value) =>
        value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    /// <summary>A registered task can be disabled or still point at an executable that was moved.</summary>
    public async Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default)
    {
        var result = await _runner.RunAsync(
            "schtasks.exe", $"/Query /TN \"{TaskName}\" /XML", elevate: false, cancellationToken).ConfigureAwait(false);
        if (!result.Success || string.IsNullOrWhiteSpace(result.StandardOutput)) return false;
        try
        {
            var task = XElement.Parse(result.StandardOutput);
            var ns = task.Name.Namespace;
            // Task Scheduler omits Enabled when it has its default value (true).
            bool Enabled(XElement? node) => (bool?)node?.Element(ns + "Enabled") ?? true;
            if (!Enabled(task.Element(ns + "Settings")) ||
                task.Element(ns + "Triggers")?.Elements(ns + "LogonTrigger").Any(Enabled) != true) return false;

            var command = task.Element(ns + "Actions")?.Element(ns + "Exec")?.Element(ns + "Command")?.Value;
            return !string.IsNullOrWhiteSpace(command) &&
                File.Exists(Unquote(Environment.ExpandEnvironmentVariables(command.Trim())));
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or FormatException)
        {
            AppLog.Warn("The sign-in task definition could not be parsed", ex.Message);
            return false;
        }
    }

    // Disabled tasks still need inspection and removal during cleanup.
    public async Task<bool> IsRegisteredAsync(CancellationToken cancellationToken = default)
    {
        var result = await _runner.RunAsync(
            "schtasks.exe", $"/Query /TN \"{TaskName}\"", elevate: false, cancellationToken).ConfigureAwait(false);
        return result.Success;
    }

    /// <summary>
    /// The <c>&lt;Command&gt;</c> element of a task definition, or an empty string when the XML has none. Read with a
    /// substring rather than an XML parser: the document carries a namespace and a schema location, and the one value
    /// this needs is a single element.
    /// </summary>
    public static string ReadCommandFromTaskXml(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return "";

        const string open = "<Command>";
        const string close = "</Command>";

        int start = xml.IndexOf(open, StringComparison.OrdinalIgnoreCase);
        if (start < 0) return "";

        start += open.Length;
        int end = xml.IndexOf(close, start, StringComparison.OrdinalIgnoreCase);
        if (end < 0) return "";

        // The command is quoted in the definition, and an XML writer may spell a quote as &quot;. Both are the same
        // command, and the path handed to the location gate has to be the one the task engine runs.
        return DecodeXmlText(xml[start..end].Trim());
    }

    private static string DecodeXmlText(string text) =>
        text.Replace("&quot;", "\"")
            .Replace("&apos;", "'")
            .Replace("&lt;", "<")
            .Replace("&gt;", ">")
            .Replace("&amp;", "&");

    /// <summary>
    /// Decides whether the executable may be registered for a sign-in launch with an administrator token and no
    /// prompt, from the real permissions of the file and of every folder above it. The two questions are asked in
    /// the order that gives the user the more useful reason.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>
    /// <see cref="DirectoryTrust.IsExecutableTrusted(string)"/> — another account can change the file, its folder or
    /// a folder above it. This is the same predicate the elevated WMI helper is launched behind (WmiWorkerLauncher):
    /// the two paths hand out the same thing, an administrator token for a file at a path, so they have to agree
    /// about which paths are safe.
    /// </item>
    /// <item>
    /// <see cref="DirectoryTrust.IsAdministratorOnly(string)"/> — the signed-in user can change the file, add a file
    /// beside it, or owns something on the way to it. The helper question allows the user, because the user approves
    /// that launch every time; this one does not, because nobody approves it.
    /// </item>
    /// </list>
    /// <para>
    /// Both refuse what they cannot read. The entry is registered once and runs at every sign-in after that, so a
    /// location nobody could check is not a location to hand an administrator token to.
    /// </para>
    /// </remarks>
    public static AutoStartRefusal CheckLocation(string exePath)
    {
        if (!DirectoryTrust.IsExecutableTrusted(exePath, out var reason))
        {
            AppLog.Warn("The autostart location was refused", reason ?? exePath);
            return AutoStartRefusal.WritableFolder;
        }

        if (!DirectoryTrust.IsAdministratorOnly(exePath, out reason))
        {
            AppLog.Warn("The autostart location can be changed by the signed-in user", reason ?? exePath);
            return AutoStartRefusal.UserWritableFolder;
        }

        return AutoStartRefusal.None;
    }

    /// <summary>
    /// Reads the task that is registered and decides whether it may stay. Nothing is changed here.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An entry this build would refuse to create may still be registered: an earlier build pointed it at a folder
    /// under the profile, and it still launches whatever is at that path with an administrator token at every
    /// sign-in. So the command is read back from the task definition and asked the same question
    /// (<see cref="CheckLocation"/>).
    /// </para>
    /// <para>
    /// The query is not elevated, and it does not have to be: reading a task is allowed to the account it runs as.
    /// A definition that cannot be read is answered <see cref="AutoStartRegistration.Untrusted"/> rather than
    /// trusted: an entry nobody can check is an entry nobody can vouch for.
    /// </para>
    /// </remarks>
    public async Task<AutoStartRegistration> InspectRegistrationAsync(CancellationToken cancellationToken = default)
    {
        if (!await IsRegisteredAsync(cancellationToken).ConfigureAwait(false))
        {
            return AutoStartRegistration.None;
        }

        var result = await _runner.RunAsync(
            "schtasks.exe", $"/Query /TN \"{TaskName}\" /XML", elevate: false, cancellationToken).ConfigureAwait(false);

        string command = result.Success ? ReadCommandFromTaskXml(result.StandardOutput) : "";
        if (string.IsNullOrWhiteSpace(command))
        {
            AppLog.Warn("The registered autostart task could not be read",
                $"exit code {result.ExitCode}: {FirstLine(result.StandardError)}");
            return AutoStartRegistration.Untrusted;
        }

        string target = Unquote(Environment.ExpandEnvironmentVariables(command));
        return _checkLocation(target) == AutoStartRefusal.None
            ? AutoStartRegistration.Trusted
            : AutoStartRegistration.Untrusted;
    }

    /// <summary>
    /// Whether the elevated entry may be registered from where this executable sits, answered without registering,
    /// deleting or recording anything: the same verdict <see cref="EnableAsync"/> reaches, so the settings page can
    /// offer the ordinary sign-in entry before the user has clicked a switch that would be refused. An unknown path is
    /// answered <see cref="AutoStartRefusal.None"/> here; enabling reports that failure itself.
    /// </summary>
    public AutoStartRefusal PreflightLocation()
    {
        string? exePath = _executablePath();
        return string.IsNullOrWhiteSpace(exePath) ? AutoStartRefusal.None : JudgeLocation(exePath);
    }

    /// <summary>
    /// True when the ordinary Run entry may be offered because the elevated one is refused for the location: no other
    /// account can change the executable or anything above it. This is the predicate the elevated WMI helper is
    /// launched behind (<see cref="DirectoryTrust.IsExecutableTrusted(string)"/>), so the two agree about which paths
    /// hand out a launch as this user. Reads permissions only; an unknown path is not safe.
    /// </summary>
    public bool IsPlainFallbackSafe()
    {
        string? exePath = _executablePath();
        return !string.IsNullOrWhiteSpace(exePath) && _plainFallbackTrusted(exePath);
    }

    /// <summary>
    /// The one place the location is judged, for both <see cref="EnableAsync"/> and <see cref="PreflightLocation"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A copy running out of a temp folder or Downloads is not a program the user installed: it is a file that will be
    /// gone, or replaced, by the time the task fires. Registering it with HighestAvailable would hand whatever ends up
    /// at that path an elevated logon start.
    /// </para>
    /// <para>
    /// That name test is not an access test. A folder such as C:\WinTools is neither temp nor Downloads, yet on a stock
    /// Windows the drive root grants Authenticated Users modify to everything created beneath it, so any local account
    /// can replace the executable between this check and the logon that runs it. The task is registered at
    /// HighestAvailable, so that replacement would run with an administrator token and no prompt.
    /// </para>
    /// <para>
    /// The second question is the one the audit added: the signed-in user's own processes, at medium integrity, must
    /// not be able to change the file either. The task runs at sign-in with no prompt, so a folder under the profile —
    /// which the UAC-asking helper path accepts, because the user approves that launch every time — is not a home for
    /// it.
    /// </para>
    /// </remarks>
    private AutoStartRefusal JudgeLocation(string exePath) =>
        IsUnsafeAutostartLocation(exePath) ? AutoStartRefusal.DownloadOrTempFolder : _checkLocation(exePath);

    /// <summary>
    /// Registers the task and removes the standard Run entry, so logon starts NitroLite once. Returns
    /// <see cref="ElevatedStartupOutcome.Cancelled"/> when the user declined the prompt, having changed nothing.
    /// </summary>
    public async Task<ElevatedStartupResult> EnableAsync(bool startMinimized, CancellationToken cancellationToken = default)
    {
        string? exePath = _executablePath();
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return Fail("the executable path is unknown");
        }

        // A dev build runs under dotnet.exe or a test host, so this is a warning rather than a refusal: the shipped
        // app always resolves to NitroLite.exe, and refusing would make the feature untestable.
        if (!IsDesktopExecutable(exePath))
        {
            AppLog.Warn("The autostart target is not the expected executable",
                $"{exePath} (expected: {ExpectedExecutableName})");
        }

        // The location questions live in one place (JudgeLocation) so the settings page's up-front check and this
        // refusal can never disagree about a folder.
        var location = JudgeLocation(exePath);
        if (location != AutoStartRefusal.None)
        {
            string why = location switch
            {
                AutoStartRefusal.DownloadOrTempFolder =>
                    "the executable runs from a temporary or download folder, so it must not be registered for autostart",
                AutoStartRefusal.WritableFolder =>
                    "the executable sits in a folder another local account can write to, so it must not be registered for an elevated autostart",
                _ =>
                    "the executable sits in a folder the signed-in user can change without an administrator token, so it must not be registered for an elevated autostart"
            };
            var refused = Fail($"{why}: {exePath}");
            LastRefusal = location;
            return refused;
        }

        string? userId = _userId();
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Fail("the current user's SID could not be read");
        }

        string arguments = BuildTaskArguments(startMinimized);

        // Already elevated: the definition goes straight into the Task Scheduler through COM, so no file is written
        // and there is no window in which one could be swapped for another.
        if (_isElevated())
        {
            string? comError = _registerTask(TaskName, exePath, arguments, userId);
            if (comError == null) return FinishEnable();

            AppLog.Warn("The task could not be registered via COM; falling back to schtasks", comError);
        }

        // Not elevated, or COM refused: schtasks needs the definition on disk. The file is held open read-only with
        // FileShare.Read for the whole call, so no other process can replace it while the UAC prompt is up.
        string xml = BuildTaskXml(exePath, arguments, userId);
        string tempPath = _tempFilePath();

        try
        {
            using var hold = await WriteAndHoldAsync(tempPath, xml, cancellationToken).ConfigureAwait(false);

            var result = await _runner.RunAsync(
                "schtasks.exe",
                $"/Create /TN \"{TaskName}\" /XML \"{tempPath}\" /F",
                elevate: !_isElevated(),
                cancellationToken).ConfigureAwait(false);

            if (result.Cancelled)
            {
                LastError = "the user declined the elevation prompt";
                AppLog.Info("Permission for autostart with administrator rights was not granted",
                    "The user chose No in the UAC prompt; the task was not created.");
                return ElevatedStartupResult.Cancelled(LastError);
            }

            if (!result.Success)
            {
                return Fail($"schtasks /Create exited with {result.ExitCode}: {FirstLine(result.StandardError)}");
            }
        }
        catch (Exception ex)
        {
            return Fail($"{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            // The XML is a temporary file, not a record: leaving it behind would litter the temp folder with a
            // definition that no longer matches the registered task.
            try { File.Delete(tempPath); } catch { }
        }

        return FinishEnable();
    }

    /// <summary>
    /// Writes the task definition and hands back a read-only handle that keeps it frozen for as long as it is open.
    /// <para>
    /// <c>schtasks</c> reads the file as the elevated process, so the file has to exist; what must not happen is
    /// another process replacing it while the UAC prompt is on screen. <see cref="FileShare.Read"/> grants readers
    /// and denies writers and deleters, which is exactly the access <c>schtasks</c> needs and nothing more. The bytes
    /// are compared with what was written before the handle is returned, so a file that changed in the moment
    /// between the write and the reopen is refused rather than registered.
    /// </para>
    /// </summary>
    private static async Task<FileStream> WriteAndHoldAsync(string path, string xml, CancellationToken cancellationToken)
    {
        // UTF-16 with a BOM: schtasks reads the declaration and refuses a file whose encoding disagrees with it.
        var preamble = Encoding.Unicode.GetPreamble();
        var body = Encoding.Unicode.GetBytes(xml);
        var bytes = new byte[preamble.Length + body.Length];
        preamble.CopyTo(bytes, 0);
        body.CopyTo(bytes, preamble.Length);

        await using (var write = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
        {
            await write.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await write.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        var hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
        try
        {
            var readBack = new byte[bytes.Length];
            await hold.ReadExactlyAsync(readBack, cancellationToken).ConfigureAwait(false);
            if (!readBack.AsSpan().SequenceEqual(bytes))
            {
                throw new InvalidOperationException(
                    "the task definition changed on disk before it could be registered");
            }

            return hold;
        }
        catch
        {
            hold.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The half of <see cref="EnableAsync"/> that runs once the task exists: drop the standard Run entry so logon
    /// starts NitroLite once, and report the change.
    /// </summary>
    private ElevatedStartupResult FinishEnable()
    {
        // Two registrations would start NitroLite twice at logon. The task wins because the user just chose it.
        if (RemoveStandardAutoStart?.Invoke() == false)
        {
            AppLog.Warn("The standard startup entry could not be removed",
                "The elevated task was created; the HKCU Run entry could not be removed.");
        }

        LastError = "";
        LastRefusal = AutoStartRefusal.None;
        AppLog.Info("Elevated auto-start is on", $"task='{TaskName}'");
        return ElevatedStartupResult.Applied_();
    }

    /// <summary>Deletes the task. Returns <see cref="ElevatedStartupOutcome.Cancelled"/> when the prompt was declined.</summary>
    public async Task<ElevatedStartupResult> DisableAsync(CancellationToken cancellationToken = default)
    {
        var result = await _runner.RunAsync(
            "schtasks.exe",
            $"/Delete /TN \"{TaskName}\" /F",
            elevate: !_isElevated(),
            cancellationToken).ConfigureAwait(false);

        if (result.Cancelled)
        {
            LastError = "the user declined the elevation prompt";
            AppLog.Info("The administrator task was not removed", "The user chose No in the UAC prompt.");
            return ElevatedStartupResult.Cancelled(LastError);
        }

        // A task that is not there is the state the caller asked for, so a "cannot find" answer is a success.
        if (!result.Success && await IsRegisteredAsync(cancellationToken).ConfigureAwait(false))
        {
            return Fail($"schtasks /Delete exited with {result.ExitCode}: {FirstLine(result.StandardError)}");
        }

        LastError = "";
        LastRefusal = AutoStartRefusal.None;
        AppLog.Info("Elevated auto-start is off", $"task='{TaskName}'");
        return ElevatedStartupResult.Applied_();
    }

    /// <summary>
    /// Turns the standard Run entry on, removing the elevated task first. The order matters: if the task cannot be
    /// removed — the user declined the prompt, or Windows refused — the Run entry is left alone, because two
    /// registrations would start NitroLite twice at logon.
    /// </summary>
    public async Task<ElevatedStartupResult> EnableStandardAsync(bool startMinimized, CancellationToken cancellationToken = default)
    {
        if (await IsRegisteredAsync(cancellationToken).ConfigureAwait(false))
        {
            var removed = await DisableAsync(cancellationToken).ConfigureAwait(false);
            if (!removed.Applied) return removed;
        }

        if (SetStandardAutoStart?.Invoke(startMinimized) == false)
        {
            return Fail("the Run entry could not be written");
        }

        LastError = "";
        LastRefusal = AutoStartRefusal.None;
        return ElevatedStartupResult.Applied_();
    }

    /// <summary>True when either registration exists, which is what the settings row reports.</summary>
    public async Task<bool> IsAnyAutoStartEnabledAsync(CancellationToken cancellationToken = default) =>
        await IsEnabledAsync(cancellationToken).ConfigureAwait(false)
        || IsStandardAutoStartEnabled?.Invoke() == true;

    private ElevatedStartupResult Fail(string detail)
    {
        LastError = detail;
        LastRefusal = AutoStartRefusal.None;
        AppLog.Warn("Autostart with administrator rights could not be changed", detail);
        return ElevatedStartupResult.Failed(detail);
    }

    private static string FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        int newline = text.IndexOfAny(['\r', '\n']);
        return (newline < 0 ? text : text[..newline]).Trim();
    }
}
