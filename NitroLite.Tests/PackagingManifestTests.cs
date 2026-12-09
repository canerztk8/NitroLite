using System.IO;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The version of a release is written by hand into the Scoop manifest, the winget manifests and the issue
/// template, next to the version the project builds with. They are edited in one sitting, and the one that is
/// forgotten is the one a user is asked for in a bug report or that a package manager refuses to install, so
/// the five places are held together here.
/// </summary>
public class PackagingManifestTests
{
    private const string Manifests = "packaging/winget/manifests/c/canerztk8/NitroLite";

    [Fact]
    public void ScoopWingetAndTheIssueTemplate_CarryTheVersionOfTheDesktopProject()
    {
        var root = RepoRoot();

        // The project is where the version comes from: the assembly and the zip in the release are built from it.
        var project = XDocument.Load(Path.Combine(root, "NitroLite.Desktop", "NitroLite.Desktop.csproj"));
        var version = project.Descendants("Version").Select(element => element.Value.Trim()).Single();
        Assert.Matches(@"^\d+\.\d+\.\d+$", version);

        // Scoop: the version, and the one archive of the release with its digest.
        var scoop = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "packaging", "scoop", "nitrolite.json")));
        Assert.NotNull(scoop);
        Assert.Equal(version, (string?)scoop["version"]);

        var archive = scoop["architecture"]?["64bit"];
        Assert.NotNull(archive);
        var url = (string?)archive["url"];
        var hash = (string?)archive["hash"];
        Assert.NotNull(url);
        Assert.NotNull(hash);
        Assert.EndsWith("/download/v" + version + "/NitroLite-v" + version + "-win-x64.zip", url, StringComparison.Ordinal);
        Assert.Matches("^[0-9A-Fa-f]{64}$", hash);

        // winget: a folder for this version, and the same archive with the same digest in it.
        var folder = Path.Combine(root, Manifests, version);
        Assert.True(Directory.Exists(folder), Manifests + " has no folder for version " + version);

        var installer = File.ReadAllText(Path.Combine(folder, "canerztk8.NitroLite.installer.yaml"));
        Assert.Equal(version, Field(installer, "PackageVersion"));
        Assert.Equal(url, Field(installer, "InstallerUrl"));
        Assert.Equal(hash, Field(installer, "InstallerSha256"), StringComparer.OrdinalIgnoreCase);

        var manifest = File.ReadAllText(Path.Combine(folder, "canerztk8.NitroLite.yaml"));
        Assert.Equal(version, Field(manifest, "PackageVersion"));

        var locale = File.ReadAllText(Path.Combine(folder, "canerztk8.NitroLite.locale.en-US.yaml"));
        Assert.Equal(version, Field(locale, "PackageVersion"));
        Assert.EndsWith("/releases/tag/v" + version, Field(locale, "ReleaseNotesUrl"), StringComparison.Ordinal);

        // The issue template asks for the version a user has, so it names the one that was released.
        var bugReport = File.ReadAllLines(Path.Combine(root, ".github", "ISSUE_TEMPLATE", "bug_report.yml"));
        var placeholder = bugReport.Select(line => line.Trim())
            .Single(line => line.StartsWith("placeholder: v", StringComparison.Ordinal));
        Assert.Equal("placeholder: v" + version, placeholder);
    }

    [Fact]
    public void WingetFolderName_AndScoopUrl_AgreeOnEveryManifestFolder()
    {
        // The folders of the earlier versions stay, and each one describes its own version: a folder that was
        // copied forward without its content edited would offer the wrong archive under the right name.
        var root = Path.Combine(RepoRoot(), Manifests);
        foreach (var folder in Directory.GetDirectories(root))
        {
            var version = Path.GetFileName(folder);
            var installer = File.ReadAllText(Path.Combine(folder, "canerztk8.NitroLite.installer.yaml"));
            Assert.Equal(version, Field(installer, "PackageVersion"));
            Assert.EndsWith("/download/v" + version + "/NitroLite-v" + version + "-win-x64.zip", Field(installer, "InstallerUrl"),
                StringComparison.Ordinal);
        }
    }

    /// <summary>The value of a <c>name: value</c> line of a manifest, indented or not, read as text: the manifests
    /// are small and flat, and a second YAML reader in the test project is not worth what it costs.</summary>
    private static string Field(string yaml, string name)
    {
        var match = Regex.Match(yaml, @"^[ \t]*" + Regex.Escape(name) + @":[ \t]*(\S+)[ \t]*\r?$", RegexOptions.Multiline);
        Assert.True(match.Success, "the manifest has no line for " + name);
        return match.Groups[1].Value;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NitroLite.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("NitroLite.sln was not found above the test folder.");
    }
}
