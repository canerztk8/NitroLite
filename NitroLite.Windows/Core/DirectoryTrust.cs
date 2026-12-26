using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace NitroLite.Core;

/// <summary>One access-control entry of a file or folder, reduced to what <see cref="DirectoryTrust"/> decides on.</summary>
/// <param name="Sid">The account or group the entry is written for.</param>
/// <param name="Rights">The rights it grants or denies.</param>
/// <param name="Allow">True for an allow entry, false for a deny entry.</param>
/// <param name="InheritOnly">
/// True when the entry is a template for children of the folder rather than a right on the folder itself
/// (<c>(IO)</c>).
/// </param>
/// <param name="IsInherited">True when the entry came down from a folder above rather than being written here.</param>
internal readonly record struct AccessGrant(
    string Sid, FileSystemRights Rights, bool Allow, bool InheritOnly, bool IsInherited = false);

/// <summary>The owner and the access entries of one file or folder.</summary>
/// <param name="OwnerSid">The owner. Null when it could not be read.</param>
/// <param name="Grants">Every entry, explicit and inherited.</param>
internal sealed record AccessSnapshot(string? OwnerSid, IReadOnlyList<AccessGrant> Grants);

/// <summary>
/// Reads the owner and the access entries of one path. Behind an interface so every rule in <see cref="DirectoryTrust"/>
/// can be tested against entries this machine does not have: a grant for another account, an unreadable descriptor, an
/// owner nobody expects.
/// </summary>
internal interface IAccessReader
{
    /// <summary>
    /// The descriptor of the object at <paramref name="path"/>, or null when it cannot be read: the object does not
    /// exist, the caller has no access to its descriptor, or the file system does not keep one.
    /// </summary>
    /// <param name="path">A full path.</param>
    /// <param name="directory">True when the path is a folder.</param>
    AccessSnapshot? Read(string path, bool directory);

    /// <summary>
    /// The SID of the account asking: the signed-in user, whose own write rights the helper question allows. Null
    /// when it cannot be read, in which case no entry is allowed on the user's behalf.
    /// </summary>
    string? CurrentUserSid { get; }
}

/// <summary>The real reader: the file system's own answer.</summary>
internal sealed class FileSystemAccessReader : IAccessReader
{
    /// <summary>Stateless, so one instance serves every caller.</summary>
    public static readonly FileSystemAccessReader Instance = new();

    private static readonly Lazy<string?> UserSid = new(ReadCurrentUserSid);

    /// <inheritdoc />
    public string? CurrentUserSid => UserSid.Value;

    /// <summary>The signed-in user's SID, or null when it cannot be read (which keeps every entry untrusted).</summary>
    private static string? ReadCurrentUserSid()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User?.Value;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException
                                      or InvalidOperationException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public AccessSnapshot? Read(string path, bool directory)
    {
        try
        {
            const AccessControlSections sections = AccessControlSections.Access | AccessControlSections.Owner;
            FileSystemSecurity security = directory
                ? new DirectoryInfo(path).GetAccessControl(sections)
                : new FileInfo(path).GetAccessControl(sections);

            var grants = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .Select(rule => new AccessGrant(
                    rule.IdentityReference.Value,
                    rule.FileSystemRights,
                    rule.AccessControlType == AccessControlType.Allow,
                    (rule.PropagationFlags & PropagationFlags.InheritOnly) != 0,
                    rule.IsInherited))
                .ToList();

            var owner = security.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            return new AccessSnapshot(owner?.Value, grants);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException
                                      or InvalidOperationException or ArgumentException or System.Security.SecurityException)
        {
            return null;
        }
    }
}

/// <summary>
/// Answers the one question that decides whether a directory is a safe home for an executable NitroLite is about to
/// launch with an administrator token: who can change what is there.
/// <para>
/// The answer comes from an allow list, not from a list of known-bad groups. Every entry that grants a change right
/// on the executable, on its folder or on any folder above it has to be written for a principal this class trusts;
/// one entry for anybody else makes the path untrusted. A list of bad groups answered "trusted" for a grant written
/// for one specific account, a domain group or a service account, because none of those were on the list.
/// </para>
/// <para>
/// Two questions are asked, by two separate methods, because they protect two different things:
/// </para>
/// <list type="bullet">
/// <item>
/// <see cref="IsExecutableTrusted(string)"/>: can <em>another account</em> change the executable? The signed-in user
/// may: a portable or Scoop build lives under the user's own profile and has to keep working, and the user is the
/// boundary that user already sits behind. This is the question the UAC-asking WMI helper is launched behind.
/// </item>
/// <item>
/// <see cref="IsAdministratorOnly(string)"/>: can the signed-in user, <em>without an administrator token</em>, change
/// the executable, replace it, or plant a file next to it? This is the question a sign-in task that runs the
/// executable with an administrator token and no prompt is registered behind. There the user is one of the
/// principals that must be kept out.
/// </item>
/// </list>
/// <para>
/// Both fail closed. A descriptor that cannot be read is not evidence that nothing is wrong, so it is a refusal; so
/// is an owner nobody expects, because an owner can rewrite the permissions and then write whatever they like.
/// </para>
/// </summary>
public static class DirectoryTrust
{
    /// <summary><c>NT AUTHORITY\SYSTEM</c>.</summary>
    private const string SystemSid = "S-1-5-18";

    /// <summary><c>BUILTIN\Administrators</c>.</summary>
    private const string AdministratorsSid = "S-1-5-32-544";

    /// <summary><c>NT SERVICE\TrustedInstaller</c>, the owner of the Windows system files.</summary>
    private const string TrustedInstallerSid = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";

    /// <summary><c>WinBuiltinUsersSid</c>: every local account, including the low-privilege ones.</summary>
    private const string UsersSid = "S-1-5-32-545";

    /// <summary><c>WinWorldSid</c>.</summary>
    private const string EveryoneSid = "S-1-1-0";

    /// <summary><c>WinAuthenticatedUserSid</c>: anything that logged on, which includes network and service logons.</summary>
    private const string AuthenticatedUsersSid = "S-1-5-11";

    /// <summary><c>WinInteractiveSid</c>: whoever is sitting at the console.</summary>
    private const string InteractiveSid = "S-1-5-4";

    /// <summary>
    /// Rights that let a principal change or replace an existing file: write, append, delete, or take ownership of
    /// it. <see cref="FileSystemRights.ReadAndExecute"/> and <see cref="FileSystemRights.Synchronize"/> are deliberately
    /// absent — every reader gets those, and they let nobody modify anything.
    /// </summary>
    private const FileSystemRights ReplacingRights =
        FileSystemRights.WriteData |
        FileSystemRights.AppendData |
        FileSystemRights.Delete |
        FileSystemRights.WriteAttributes |
        FileSystemRights.WriteExtendedAttributes |
        FileSystemRights.DeleteSubdirectoriesAndFiles |
        FileSystemRights.TakeOwnership |
        FileSystemRights.ChangePermissions;

    /// <summary>
    /// The subset that matters on a <em>directory</em>: rights that let a principal remove or replace files that
    /// already exist in it. <see cref="FileSystemRights.WriteData"/> on a directory only means "create new files",
    /// which cannot overwrite an existing executable, so it is deliberately excluded here.
    /// <para>
    /// That exclusion does not make a drive-root install trusted, and must not be read as if it did: a file created
    /// in such a folder inherits <c>Modify</c> from the drive root itself, which <see cref="ReplacingRights"/> does
    /// read on the file. It only keeps the folder's own "create" grant from being counted a second time.
    /// </para>
    /// </summary>
    private const FileSystemRights ReplacingChildRights =
        FileSystemRights.DeleteSubdirectoriesAndFiles |
        FileSystemRights.TakeOwnership |
        FileSystemRights.ChangePermissions;

    /// <summary>
    /// What makes a folder one where a file can be <em>planted</em> next to the executable: create files, create
    /// subfolders, change attributes, delete. Only the stricter question (<see cref="IsAdministratorOnly(string)"/>)
    /// asks this of the executable's own folder, and only of that folder. A principal who can add a file beside
    /// NitroLite.exe can put a library or a configuration file there that the elevated process loads.
    /// </summary>
    private const FileSystemRights PlantingRights =
        FileSystemRights.Write |
        FileSystemRights.Delete |
        FileSystemRights.DeleteSubdirectoriesAndFiles |
        FileSystemRights.TakeOwnership |
        FileSystemRights.ChangePermissions;

    /// <summary>
    /// <c>GENERIC_ALL</c>, <c>GENERIC_WRITE</c> and <c>GENERIC_READ</c>. <see cref="FileSystemRights"/> has no member
    /// for them, and an entry written by a tool rather than through the Explorer dialog can carry them unmapped. They
    /// are expanded to the specific rights they stand for before any mask is applied.
    /// </summary>
    private const FileSystemRights GenericAll = (FileSystemRights)0x10000000;
    private const FileSystemRights GenericExecute = (FileSystemRights)0x20000000;
    private const FileSystemRights GenericWrite = (FileSystemRights)0x40000000;
    private const FileSystemRights GenericRead = unchecked((FileSystemRights)0x80000000);

    /// <summary>What <c>FILE_GENERIC_WRITE</c> stands for on a file system object.</summary>
    private const FileSystemRights GenericWriteRights =
        FileSystemRights.ReadPermissions |
        FileSystemRights.WriteData |
        FileSystemRights.WriteAttributes |
        FileSystemRights.WriteExtendedAttributes |
        FileSystemRights.AppendData |
        FileSystemRights.Synchronize;

    /// <summary>Who is on the allow list. The two meanings of this class differ in exactly one entry.</summary>
    private enum TrustLevel
    {
        /// <summary>The signed-in user, SYSTEM, Administrators and TrustedInstaller.</summary>
        UserOrSystem,

        /// <summary>SYSTEM, Administrators and TrustedInstaller. Not the signed-in user.</summary>
        /// <remarks>
        /// These are the three principals a medium-integrity process of the signed-in user cannot act as: the user's
        /// own SID is not among them, and the Administrators group is deny-only in a filtered token.
        /// </remarks>
        AdministratorsOnly
    }

    /// <summary>
    /// True when the executable itself is safe to launch with an administrator token <em>after the user has agreed</em>:
    /// no principal other than the signed-in user, SYSTEM, Administrators and TrustedInstaller can modify, delete or
    /// replace the file, its folder or any folder above it.
    /// <para>
    /// A portable install under the profile is trusted because the entries there are written for the signed-in user.
    /// Program Files is trusted because writing there needs an administrator. A folder created directly under a drive
    /// root (for example <c>C:\WinTools</c>) is refused on a stock Windows: the drive root grants <c>Authenticated
    /// Users</c> modify to everything created beneath it, so the files in that folder are replaceable by any local
    /// account between this check and the launch of the elevated helper. The refusal message and the README say so,
    /// and send the user to a location where the answer is yes.
    /// </para>
    /// <para>
    /// False when any entry granting a change right is written for anybody else, when the owner of the file or of a
    /// folder on the way to it is anybody else, or when any of it cannot be read. The profile is read like every
    /// other path: a folder the user shared with another account is under the profile too.
    /// </para>
    /// </summary>
    public static bool IsExecutableTrusted(string? executablePath) => IsExecutableTrusted(executablePath, out _);

    /// <summary>
    /// The same answer, with the reason when it is no: which path grants which right to which principal. The two
    /// callers that refuse (the WMI helper launch and the elevated autostart) surface their own sentence; this text is
    /// for the log line next to it, so a user running from <c>C:\WinTools</c> can see that the grant is inherited
    /// from the drive root rather than something they did.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The executable and its folder are not the whole story. Whoever can rename or delete <em>any</em> ancestor
    /// folder can move the whole tree aside and put a folder of the same name, with a binary of their choosing, in
    /// its place — and the launch by path then runs that. So every ancestor up to the volume root is read:
    /// </para>
    /// <list type="bullet">
    /// <item><c>DELETE</c>, <c>WRITE_DAC</c> or <c>WRITE_OWNER</c> on an ancestor folder itself — the folder can be
    /// renamed away, or its ACL rewritten to allow it.</item>
    /// <item><c>FILE_DELETE_CHILD</c>, <c>WRITE_DAC</c> or <c>WRITE_OWNER</c> on the folder above it — its parent
    /// can remove or rename it whatever the folder's own ACL says.</item>
    /// </list>
    /// <para>
    /// "Create folders" (<c>FILE_ADD_SUBDIRECTORY</c>) on a parent is deliberately not a refusal on its own. It only
    /// lets a principal add a <em>new</em> folder next to the existing one, not replace it, and every stock
    /// <c>C:\</c> grants it to Authenticated Users — counting it would refuse Program Files. The replacement still
    /// needs the old folder gone, which is the delete right above.
    /// </para>
    /// <para>
    /// Inherit-only entries are skipped: they describe what children receive, not a right on the folder itself (the
    /// drive root's <c>Authenticated Users:(OI)(CI)(IO)(M)</c> is the example). The children that do receive it carry
    /// it as an inherited entry of their own, which is read when the walk reaches them.
    /// </para>
    /// </remarks>
    public static bool IsExecutableTrusted(string? executablePath, out string? reason) =>
        IsTrusted(executablePath, TrustLevel.UserOrSystem, FileSystemAccessReader.Instance, out reason);

    /// <summary>
    /// True when nothing on the way to the executable can be changed by the signed-in user <em>without an
    /// administrator token</em>: only SYSTEM, <c>BUILTIN\Administrators</c> and <c>TrustedInstaller</c> hold a change
    /// right on the file, on its folder or on any folder above it, only they may add a file to the executable's own
    /// folder, and only they own any of them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the question behind a launch that runs the executable with an administrator token and nobody to
    /// approve it (the sign-in task). A folder the user can write to is not a home for such a launch: any process
    /// running as the user at medium integrity can replace the file, or put a library beside it, and the next sign-in
    /// runs that with the token. So here the signed-in user is one of the principals that must be kept out, and a
    /// portable install under the profile is refused while <see cref="IsExecutableTrusted(string)"/> accepts it.
    /// </para>
    /// <para>
    /// The question about folders above the executable's own is the narrower one, the same for both methods: can a
    /// principal remove or re-permission the folder below? Adding a sibling folder replaces nothing. Counting the
    /// right to create files on every ancestor would refuse every install, because a stock <c>C:\</c> grants
    /// Authenticated Users the right to create folders in it.
    /// </para>
    /// </remarks>
    public static bool IsAdministratorOnly(string? executablePath) => IsAdministratorOnly(executablePath, out _);

    /// <summary>The same answer with the reason, in the shape <see cref="IsExecutableTrusted(string, out string?)"/>
    /// gives it.</summary>
    public static bool IsAdministratorOnly(string? executablePath, out string? reason) =>
        IsTrusted(executablePath, TrustLevel.AdministratorsOnly, FileSystemAccessReader.Instance, out reason);

    /// <summary>
    /// <see cref="IsAdministratorOnly(string)"/> asked of a folder about to receive an install: nobody but an
    /// administrator may change it, add a file to it, or remove or re-permission it or anything above it.
    /// </summary>
    public static bool IsDirectoryAdministratorOnly(string directory, out string? reason) =>
        IsDirectoryAdministratorOnly(directory, FileSystemAccessReader.Instance, out reason);

    /// <summary>The rule with a scripted descriptor source, for the tests.</summary>
    internal static bool IsDirectoryAdministratorOnly(string directory, IAccessReader reader, out string? reason) =>
        WalkFolders(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)), TrustLevel.AdministratorsOnly,
            null, reader, out reason);

    /// <summary>
    /// <see cref="IsExecutableTrusted(string)"/> with <paramref name="userSid"/> as the user, for an elevated process
    /// acting for someone else: a prompt answered with another account's password leaves the token's own SID useless.
    /// </summary>
    internal static bool IsExecutableTrustedFor(string executablePath, string userSid, IAccessReader? reader = null) =>
        IsTrusted(executablePath, TrustLevel.UserOrSystem,
            new ForUser(reader ?? FileSystemAccessReader.Instance, userSid), out _);

    private sealed class ForUser(IAccessReader inner, string userSid) : IAccessReader
    {
        public string? CurrentUserSid => userSid;
        public AccessSnapshot? Read(string path, bool directory) => inner.Read(path, directory);
    }

    /// <summary>The rule with a scripted descriptor source, for the tests.</summary>
    internal static bool IsExecutableTrusted(string? executablePath, IAccessReader reader, out string? reason) =>
        IsTrusted(executablePath, TrustLevel.UserOrSystem, reader, out reason);

    /// <summary>The rule with a scripted descriptor source, for the tests.</summary>
    internal static bool IsAdministratorOnly(string? executablePath, IAccessReader reader, out string? reason) =>
        IsTrusted(executablePath, TrustLevel.AdministratorsOnly, reader, out reason);

    /// <summary>
    /// The walk both questions share: the file, its folder, then every folder above it up to the root. The two
    /// questions differ in who is on the allow list and in whether adding a file to the executable's own folder
    /// counts; everything else is the same reading of the same descriptors.
    /// </summary>
    private static bool IsTrusted(string? executablePath, TrustLevel level, IAccessReader reader, out string? reason)
    {
        reason = null;
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            reason = "no executable path";
            return false;
        }

        string full;
        try
        {
            full = Path.GetFullPath(executablePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException
                                      or System.Security.SecurityException)
        {
            reason = "the path could not be resolved";
            return false;
        }

        string? userSid = level == TrustLevel.UserOrSystem ? reader.CurrentUserSid : null;

        // The file. Its own entries are the ones that let a principal overwrite it in place.
        var file = Read(reader, full, directory: false);
        if (file == null)
        {
            reason = $"{full}: the file does not exist or its permissions could not be read";
            return false;
        }
        if (!IsAllowed(file.OwnerSid, level, userSid))
        {
            reason = $"{full}: owned by {Describe(file.OwnerSid)}";
            return false;
        }
        foreach (var grant in file.Grants)
        {
            if (GrantsRight(grant, ReplacingRights, level, userSid))
            {
                reason = Describe(full, grant, "can modify or replace the file");
                return false;
            }
        }

        // Deleting the file out from under the launcher is the other way to swap the binary, and that right lives on
        // the parent directory, not on the file. Creating new files in the folder is not enough to replace an existing
        // one, so a folder is read with the child-replacing subset; the stricter question also reads the executable's
        // own folder for the right to add a file beside it. Every folder above is read for the rights that would
        // remove or re-permission the folder below it, and each folder below the root is also read for a right to
        // delete, rename or re-permission itself.
        return WalkFolders(Path.GetDirectoryName(full), level, userSid, reader, out reason);
    }

    /// <summary>The folder half of the walk: <paramref name="directory"/>, then every folder above it.</summary>
    private static bool WalkFolders(
        string? directory, TrustLevel level, string? userSid, IAccessReader reader, out string? reason)
    {
        reason = null;
        bool immediate = true;

        while (directory != null)
        {
            var acl = Read(reader, directory, directory: true);
            if (acl == null)
            {
                reason = $"{directory}: the folder does not exist or its permissions could not be read";
                return false;
            }
            if (!IsAllowed(acl.OwnerSid, level, userSid))
            {
                reason = $"{directory}: owned by {Describe(acl.OwnerSid)}";
                return false;
            }

            bool isRoot = Path.GetDirectoryName(directory) == null;
            bool planting = level == TrustLevel.AdministratorsOnly && immediate;
            var mask = planting ? ReplacingChildRights | PlantingRights : ReplacingChildRights;
            string what = planting ? "can change or add what is inside it" : "can delete or replace what is inside it";

            foreach (var grant in acl.Grants)
            {
                // An inherit-only entry is a template for children, not a right on this folder.
                if (grant.InheritOnly) continue;

                if (GrantsRight(grant, mask, level, userSid))
                {
                    reason = Describe(directory, grant, what);
                    return false;
                }

                // A volume root cannot be renamed or deleted, so DELETE on it means nothing.
                if (!isRoot && GrantsRight(grant, FileSystemRights.Delete, level, userSid))
                {
                    reason = Describe(directory, grant, "can rename or delete the folder");
                    return false;
                }
            }

            immediate = false;
            directory = Path.GetDirectoryName(directory);
        }

        return true;
    }

    /// <summary>One descriptor, with a reader that throws treated like one that cannot read.</summary>
    private static AccessSnapshot? Read(IAccessReader reader, string path, bool directory)
    {
        try
        {
            return reader.Read(path, directory);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException
                                      or InvalidOperationException or ArgumentException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>True when <paramref name="sid"/> is one of the principals this question trusts.</summary>
    private static bool IsAllowed(string? sid, TrustLevel level, string? userSid) =>
        sid is SystemSid or AdministratorsSid or TrustedInstallerSid
        || (level == TrustLevel.UserOrSystem && userSid != null && string.Equals(sid, userSid, StringComparison.OrdinalIgnoreCase));

    /// <summary>True when the entry hands a right in <paramref name="mask"/> to a principal that is not on the allow list.</summary>
    private static bool GrantsRight(AccessGrant grant, FileSystemRights mask, TrustLevel level, string? userSid)
    {
        if (!grant.Allow) return false;
        if ((Expand(grant.Rights) & mask) == 0) return false;
        return !IsAllowed(grant.Sid, level, userSid);
    }

    /// <summary>Replaces the generic rights with the specific rights they stand for.</summary>
    private static FileSystemRights Expand(FileSystemRights rights)
    {
        var expanded = rights & ~(GenericAll | GenericExecute | GenericWrite | GenericRead);
        if ((rights & GenericAll) != 0) expanded |= FileSystemRights.FullControl;
        if ((rights & GenericWrite) != 0) expanded |= GenericWriteRights;
        return expanded;
    }

    /// <summary>"<c>path</c>: Authenticated Users (inherited) can …" — the principal by its well-known name.</summary>
    private static string Describe(string path, AccessGrant grant, string what)
    {
        string inherited = grant.IsInherited ? " (inherited)" : "";
        return $"{path}: {Describe(grant.Sid)}{inherited} {what} ({grant.Rights})";
    }

    /// <summary>The name of a well-known principal, or its SID.</summary>
    private static string Describe(string? sid) => sid switch
    {
        null => "an account that could not be read",
        UsersSid => "Users",
        EveryoneSid => "Everyone",
        AuthenticatedUsersSid => "Authenticated Users",
        InteractiveSid => "Interactive",
        SystemSid => "SYSTEM",
        AdministratorsSid => "Administrators",
        TrustedInstallerSid => "TrustedInstaller",
        var other => other
    };

    /// <summary>
    /// True when <paramref name="path"/> sits under a folder the signed-in user owns: the profile, its roaming and
    /// local halves, or the temp folder. Such a path is writable by the user, which is what the callers that only
    /// need to know <em>that</em> ask; whether it is writable by anybody else is <see cref="IsExecutableTrusted(string)"/>.
    /// </summary>
    public static bool IsUnderUserProfile(string? path, IEnumerable<string>? userRoots = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        try
        {
            var full = Path.GetFullPath(path);
            foreach (var root in userRoots ?? DefaultUserRoots())
            {
                if (string.IsNullOrWhiteSpace(root)) continue;

                var normalized = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)
                                 + Path.DirectorySeparatorChar;
                if (full.StartsWith(normalized, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException
                                      or System.Security.SecurityException)
        {
            return false;
        }

        return false;
    }

    private static IEnumerable<string> DefaultUserRoots()
    {
        yield return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        yield return Path.GetTempPath();
    }
}
