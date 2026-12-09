using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using NitroLite.Core;

namespace NitroLite.Windows.Core;

/// <summary>
/// The Windows meaning of <see cref="IUserDataFileProtection"/>: an explicit Medium integrity label on what the app
/// creates while elevated, and a descriptor of the log's own.
/// </summary>
/// <remarks>
/// <para>
/// A process writes with the integrity level of its token. Elevated, that is High, and everything it creates is High
/// too; a process at Medium — the window, started by the signed-in user — cannot write a High object, however
/// generous the DACL is. The label is therefore written as Medium on the data folder (inheritable, so files made in
/// it later start there), on every temporary file an atomic write is about to rename over a settings file, and on
/// the log. The elevated WMI worker's pipe gets the same correction in <c>WorkerPipe</c>.
/// </para>
/// <para>
/// The label is set with <c>LABEL_SECURITY_INFORMATION</c> alone, which needs no privilege; reading or writing the
/// audit part of the SACL would. Nothing here throws and nothing here logs (the interface says why): a failure is
/// returned as its reason and the caller reports it.
/// </para>
/// </remarks>
public sealed class WindowsUserDataFileProtection : IUserDataFileProtection
{
    private const int SeFileObject = 1;
    private const uint LabelSecurityInformation = 0x10;

    /// <summary>Medium, no write-up: the label a file has when the window itself creates it.</summary>
    private const string FileLabel = "S:(ML;;NW;;;ME)";

    /// <summary>The same, inheritable, so that what is created in the folder later starts at Medium too.</summary>
    private const string FolderLabel = "S:(ML;OICI;NW;;;ME)";

    /// <summary>
    /// Only the signed-in user, SYSTEM and the Administrators group, and nothing inherited from the folder above:
    /// %LOCALAPPDATA% is per-user, but a profile folder can grant more accounts than the log needs to be read by.
    /// </summary>
    private const string LogDacl = "D:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;FA;;;{0})";

    // The log's sidecar lock is handed over before every append, so its path is remembered and the label is
    // written once. A ring rather than a set: the temporary file of an atomic write never has the same name twice,
    // and a set would grow by one name per save for the life of the process.
    private const int Remembered = 16;
    private static readonly string[] Recent = new string[Remembered];
    private static int _next;
    private static bool _directorySwept;
    private static readonly object Gate = new();

    private static readonly Lazy<bool> Elevated = new(IsElevated, LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Lazy<string?> UserSid = new(ReadUserSid, LazyThreadSafetyMode.ExecutionAndPublication);

    public string? ProtectDirectory(string directory)
    {
        if (!Elevated.Value) return null;

        var error = Remember(directory, () => SetLabel(directory, FolderLabel));
        if (error != null) return error;

        // The folder's label reaches what is created in it from now on, not what an earlier elevated run left behind:
        // those files carry the High label and a medium-integrity run cannot write them however generous the DACL is.
        // They are relabelled here, once per process, while this one may still write their label. The walk stays at
        // the top level; subfolders are reached through their own paths when the app opens them.
        lock (Gate)
        {
            if (_directorySwept) return null;
            _directorySwept = true;
        }

        try
        {
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                var fileError = SetLabel(file, FileLabel);
                if (fileError != null) return Path.GetFileName(file) + ": " + fileError;
            }
        }
        catch (Exception ex)
        {
            return ex.Message;
        }

        return null;
    }

    public string? ProtectFile(string path)
    {
        if (!Elevated.Value) return null;
        return Remember(path, () => SetLabel(path, FileLabel));
    }

    public string? ProtectLogFile(string path)
    {
        // Not remembered: the path stays the same across a rotation while the file behind it is a new one.
        var error = SetLogDescriptor(path);
        return error ?? (Elevated.Value ? SetLabel(path, FileLabel) : null);
    }

    /// <summary>Writes the label once per path and process; a path that failed is tried again next time.</summary>
    private static string? Remember(string path, Func<string?> protect)
    {
        lock (Gate)
        {
            foreach (var seen in Recent)
            {
                if (string.Equals(seen, path, StringComparison.OrdinalIgnoreCase)) return null;
            }
        }

        var error = protect();
        if (error != null) return error;

        lock (Gate)
        {
            Recent[_next] = path;
            _next = (_next + 1) % Remembered;
        }

        return null;
    }

    /// <summary>Replaces the descriptor of the log with the one in <see cref="LogDacl"/>.</summary>
    private static string? SetLogDescriptor(string path)
    {
        try
        {
            var sid = UserSid.Value;
            if (sid == null) return "the signed-in user could not be identified";

            var security = new FileSecurity();
            security.SetSecurityDescriptorSddlForm(
                string.Format(CultureInfo.InvariantCulture, LogDacl, sid), AccessControlSections.Access);
            // Protected, so a change to the folder above does not quietly add an account to the log again.
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            new FileInfo(path).SetAccessControl(security);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Puts <paramref name="sddl"/> (a label ACE) on the file or folder, as the only label it carries.</summary>
    private static string? SetLabel(string path, string sddl)
    {
        try
        {
            // The label ACE comes from its SDDL text, as a self-relative descriptor, and is handed to the API as
            // that descriptor's SACL. Written to the file, not to a handle: the append stream is open on it.
            var descriptor = new RawSecurityDescriptor(sddl);
            var bytes = new byte[descriptor.BinaryLength];
            descriptor.GetBinaryForm(bytes, 0);

            var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                if (!GetSecurityDescriptorSacl(pinned.AddrOfPinnedObject(), out _, out var sacl, out _))
                {
                    return new Win32Exception(Marshal.GetLastWin32Error()).Message;
                }

                var status = SetNamedSecurityInfoW(
                    path, SeFileObject, LabelSecurityInformation, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, sacl);
                return status == 0 ? null : new Win32Exception(unchecked((int)status)).Message;
            }
            finally
            {
                pinned.Free();
            }
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private static bool IsElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static string? ReadUserSid()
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

    // ---------------------------------------------------------------- what a test can see

    /// <summary>
    /// Writes the file label on <paramref name="path"/> whether or not this process is elevated, and returns why it
    /// could not be written (null when it was). A test uses it to see the label without running elevated.
    /// </summary>
    internal static string? SetMediumLabelForTesting(string path) => SetLabel(path, FileLabel);

    /// <summary>The label part of the descriptor as SDDL text, or the reason it could not be read. For a diagnosis.</summary>
    internal static string ReadIntegrityLabelText(string path)
    {
        var status = GetNamedSecurityInfoW(
            path, SeFileObject, LabelSecurityInformation, out _, out _, out _, out _, out var descriptor);
        if (status != 0) return "GetNamedSecurityInfo: " + new Win32Exception(unchecked((int)status)).Message;
        try
        {
            if (!ConvertSecurityDescriptorToStringSecurityDescriptorW(
                    descriptor, 1, LabelSecurityInformation, out var text, out _))
            {
                return "ConvertSecurityDescriptorToStringSecurityDescriptor: " + new Win32Exception(Marshal.GetLastWin32Error()).Message;
            }

            try
            {
                return Marshal.PtrToStringUni(text) ?? "";
            }
            finally
            {
                LocalFree(text);
            }
        }
        finally
        {
            LocalFree(descriptor);
        }
    }

    /// <summary>
    /// The integrity label of <paramref name="path"/> as a SID (Medium is <c>S-1-16-8192</c>), or null when it has
    /// none or it cannot be read. Read with the label flag alone, which needs no privilege.
    /// </summary>
    internal static string? ReadIntegrityLabel(string path)
    {
        try
        {
            var status = GetNamedSecurityInfoW(
                path, SeFileObject, LabelSecurityInformation, out _, out _, out _, out _, out var descriptor);
            if (status != 0) return null;
            try
            {
                if (!ConvertSecurityDescriptorToStringSecurityDescriptorW(
                        descriptor, 1, LabelSecurityInformation, out var text, out _)) return null;
                try
                {
                    var sddl = Marshal.PtrToStringUni(text) ?? "";
                    var match = Regex.Match(sddl, @"\(ML;[^;]*;[^;]*;[^;]*;[^;]*;([^)]+)\)");
                    return match.Success ? new SecurityIdentifier(match.Groups[1].Value).Value : null;
                }
                finally
                {
                    LocalFree(text);
                }
            }
            finally
            {
                LocalFree(descriptor);
            }
        }
        catch
        {
            return null;
        }
    }

    // ---------------------------------------------------------------- the calls

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint SetNamedSecurityInfoW(
        string pObjectName, int objectType, uint securityInfo, IntPtr psidOwner, IntPtr psidGroup, IntPtr pDacl,
        IntPtr pSacl);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetNamedSecurityInfoW(
        string pObjectName, int objectType, uint securityInfo, out IntPtr psidOwner, out IntPtr psidGroup,
        out IntPtr pDacl, out IntPtr pSacl, out IntPtr pSecurityDescriptor);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSecurityDescriptorSacl(
        IntPtr pSecurityDescriptor, [MarshalAs(UnmanagedType.Bool)] out bool lpbSaclPresent, out IntPtr pSacl,
        [MarshalAs(UnmanagedType.Bool)] out bool lpbSaclDefaulted);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertSecurityDescriptorToStringSecurityDescriptorW(
        IntPtr pSecurityDescriptor, uint requestedSDDLRevision, uint securityInformation, out IntPtr pSDDL,
        out uint pSDDLBufferLength);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
