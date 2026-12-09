using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using Xunit;

// The whole suite runs one test at a time. It lives here rather than in a test class file because it is about the suite,
// not about any one test: the tests drive process-wide state — the TMP/TEMP variables below, Loc.Language,
// SystemToolsService.ElevatedRunnerSeam, SingleInstanceGuard.AllowSecondInstanceVariable — and a second test running
// beside them would see that state change under it. It used to sit at the top of RemainingFindingsRegressionTests.cs,
// where deleting that file would have silently turned parallelism back on.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace NitroLite.Tests;

/// <summary>
/// A private directory, deleted when the scope ends.
/// </summary>
/// <remarks>
/// <para>
/// Test data lives here rather than under ProgramData: a test that writes a two-byte <c>.exe</c> with an
/// <c>Everyone: FullControl</c> rule into a machine-wide folder leaves that file behind if the run is killed, and asks
/// every other test to share a folder whose ACLs are the machine's, not the test's. The cleanup is a real
/// <see cref="IDisposable"/> instead of a <c>catch { }</c>, so a failure inside a test still removes the tree.
/// </para>
/// <para>
/// <paramref name="root"/> exists because the two roots are not interchangeable for the trust tests. A folder under
/// <c>%TEMP%</c> inherits <c>Modify</c> from <c>%LOCALAPPDATA%\Temp</c> — measured, not assumed — so
/// <see cref="NitroLite.Windows.DirectoryTrust.IsExecutableTrusted"/> refuses it by design; a folder created directly
/// under the profile inherits nothing but the user's own full control, which is the layout those tests model.
/// </para>
/// </remarks>
internal sealed class TempFolder : IDisposable
{
    public TempFolder(string prefix = "nl-test", string? root = null)
    {
        Path = System.IO.Path.Combine(root ?? System.IO.Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    /// <summary>The directory. It exists from construction.</summary>
    public string Path { get; }

    /// <summary>A path inside <see cref="Path"/>, with its parent created.</summary>
    public string File(string relative)
    {
        var path = System.IO.Path.Combine(Path, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        return path;
    }

    /// <summary>Writes <paramref name="contents"/> to <paramref name="relative"/> and returns the path.</summary>
    public string Write(string relative, string contents = "MZ")
    {
        var path = File(relative);
        System.IO.File.WriteAllText(path, contents);
        return path;
    }

    /// <summary>
    /// Adds an allow rule to the folder itself, for the tests that model a folder somebody else can write to.
    /// </summary>
    public void Allow(FileSystemRights rights, WellKnownSidType sid, InheritanceFlags inheritance, bool directory = true)
    {
        var info = new DirectoryInfo(Path);
        var security = info.GetAccessControl(AccessControlSections.Access);
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(sid, null),
            rights,
            inheritance,
            PropagationFlags.None,
            AccessControlType.Allow));
        info.SetAccessControl(security);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
        catch (Exception)
        {
            // A file another handle still holds is the only failure here, and it must not fail the test that just ran.
        }
    }
}

/// <summary>
/// Points <see cref="System.IO.Path.GetTempPath"/> at a private folder for the length of a scope.
/// </summary>
/// <remarks>
/// The count-based tests used to compare how many <c>NitroLite-stage-*</c> folders existed in the shared <c>%TEMP%</c>
/// before and after a call, which is only stable while nothing else in the machine — a second test run, another user, a
/// real update — touches that folder. With TMP and TEMP redirected, the production code that asks for
/// <see cref="System.IO.Path.GetTempPath"/> finds this folder and nothing else, so a count is a statement about this test
/// alone. The suite is serial (see the assembly attribute above), which is what makes a process-wide variable safe here.
/// </remarks>
internal sealed class ScopedTempRoot : IDisposable
{
    private static readonly string[] Variables = ["TMP", "TEMP", "TMPDIR"];

    private readonly Dictionary<string, string?> _saved = new(StringComparer.Ordinal);
    private readonly TempFolder _folder = new("nl-temp");

    public ScopedTempRoot()
    {
        foreach (var name in Variables)
        {
            _saved[name] = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, _folder.Path);
        }
    }

    /// <summary>The private folder now standing in for the machine's temp folder.</summary>
    public string Path => _folder.Path;

    /// <summary>Every directory in the private temp folder matching <paramref name="pattern"/>.</summary>
    public string[] Directories(string pattern) => Directory.GetDirectories(Path, pattern);

    /// <summary>Every file in the private temp folder matching <paramref name="pattern"/>.</summary>
    public string[] Files(string pattern) => Directory.GetFiles(Path, pattern);

    public void Dispose()
    {
        foreach (var (name, value) in _saved)
        {
            Environment.SetEnvironmentVariable(name, value);
        }

        _folder.Dispose();
    }
}
