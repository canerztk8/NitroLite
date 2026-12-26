using System.IO;

namespace NitroLite.Core;

/// <summary>
/// Turns a library path out of <c>libraryfolders.vdf</c> into something safe to probe.
/// </summary>
/// <remarks>
/// The file is plain text in a folder the user can edit, and the value is used as a directory to enumerate. A value
/// like <c>..\..\..\Windows</c> walks the scan outside the library, and a UNC value such as <c>\\host\share</c> opens
/// an SMB session — which hands this machine's NTLM hash to whoever answered and blocks the scan until the connection
/// times out. Neither is a Steam library, so both are refused.
/// </remarks>
public static class SteamLibraryPaths
{
    /// <summary>
    /// True when <paramref name="raw"/> is an absolute local path. <paramref name="normalized"/> is the full form,
    /// with any <c>..</c> segments already resolved.
    /// </summary>
    public static bool TryNormalize(string? raw, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var text = raw.Trim();
        if (!Path.IsPathFullyQualified(text)) return false;
        if (!GameProfile.IsLocalPath(text)) return false;

        // On Windows only a drive-letter path is a local library. The UNC check above does not catch the device forms
        // (\\?\UNC\host\share, \??\UNC\…, \\.\…) and those reach a network share or a raw device all the same.
        if (OperatingSystem.IsWindows() && !IsDriveLetterPath(text)) return false;

        try
        {
            normalized = Path.GetFullPath(text);
        }
        catch
        {
            return false;
        }

        if (OperatingSystem.IsWindows() && !IsDriveLetterPath(normalized))
        {
            normalized = "";
            return false;
        }

        return normalized.Length > 0;
    }

    /// <summary>
    /// The <c>common</c> folder of every library that the <c>libraryfolders.vdf</c> under these Steam roots records.
    /// </summary>
    public static List<string> CommonFolders(IEnumerable<string> steamRoots)
    {
        var folders = new List<string>();

        foreach (var root in steamRoots)
        {
            var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf)) continue;

            try
            {
                var text = BoundedTextFile.ReadAllText(vdf);
                foreach (System.Text.RegularExpressions.Match match in
                         System.Text.RegularExpressions.Regex.Matches(text, "\"(?:path|\\d+)\"\\s+\"([^\"]+)\""))
                {
                    var library = match.Groups[1].Value.Replace(@"\\", @"\");

                    // The value is a path out of a text file the user can edit, so it is validated before it becomes
                    // a directory probe: a relative path would resolve against the working directory, and a UNC path
                    // would open an SMB session.
                    if (!SteamLibraryPaths.TryNormalize(library, out var normalized)) continue;

                    var common = Path.Combine(normalized, "steamapps", "common");
                    if (Directory.Exists(common)) folders.Add(common);
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("The Steam library file could not be read", $"{vdf}: {ex.Message}");
            }
        }

        return folders.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// The game folders inside each library root: its direct subfolders, minus the ones that are not games and the ones
    /// that are roots of their own.
    /// </summary>
    /// <param name="roots">Folders that hold one game per subfolder.</param>
    /// <param name="notGames">Subfolder names to leave out.</param>
    /// <param name="trimEnd">Drops the trailing separator, so a root and a subfolder compare equal.</param>
    public static List<string> GameFolders(
        IEnumerable<string> roots, IReadOnlyCollection<string> notGames, Func<string, string> trimEnd)
    {
        var games = new List<string>();
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint
        };

        // A root nested in another root (X:\Games\SteamLibrary\...) is a library of its own, not a game of the outer one.
        var rootList = roots.ToList();
        var rootSet = new HashSet<string>(rootList.Select(r => trimEnd(r)), StringComparer.OrdinalIgnoreCase);

        foreach (var root in rootList)
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(root, "*", options))
                {
                    var name = Path.GetFileName(dir);
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    if (rootSet.Contains(trimEnd(dir))) continue;
                    if (notGames.Any(skip => name.Equals(skip, StringComparison.OrdinalIgnoreCase))) continue;
                    games.Add(dir);
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("The game library could not be read", $"{root}: {ex.Message}");
            }
        }

        return games.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>True for <c>X:\…</c> or <c>X:/…</c>: a drive letter, a colon and a separator.</summary>
    public static bool IsDriveLetterPath(string? path) =>
        path is { Length: >= 3 } &&
        char.IsAsciiLetter(path[0]) &&
        path[1] == ':' &&
        (path[2] == '\\' || path[2] == '/');
}
