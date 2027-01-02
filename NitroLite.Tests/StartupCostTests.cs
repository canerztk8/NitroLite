using System.IO;
using System.Xml.Linq;
using NitroLite.Core;
using Xunit;

namespace NitroLite.Tests;

/// <summary>What keeps a start cheap: precompiled code in the package and the settings type prepared ahead.</summary>
public class StartupCostTests
{
    [Fact]
    public async Task WarmingUpReadsTheSettingsType() => Assert.NotNull(await SettingsManager.WarmUpAsync());

    /// <summary>Every package is published from this project, so this is the one place the setting can get lost.</summary>
    [Fact]
    public void PublishedPackagesCarryPrecompiledCode()
    {
        var project = XDocument.Load(Path.Combine(RepoRoot(), "NitroLite.Desktop", "NitroLite.Desktop.csproj"));
        var setting = Assert.Single(project.Descendants("PublishReadyToRun"));

        Assert.Equal("true", setting.Value);
        Assert.Equal("'$(RuntimeIdentifier)' != ''", setting.Parent!.Attribute("Condition")!.Value);
    }

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "NitroLite.sln"))) directory = directory.Parent;
        return directory!.FullName;
    }
}
