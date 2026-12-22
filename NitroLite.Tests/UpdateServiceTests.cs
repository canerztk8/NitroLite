using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NitroLite.Core;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The updater is the one place where NitroLite replaces its own executable, so every branch that can leave the
/// user without a working app is pinned here: the package layout, the digest check, the swap and its rollback.
/// </summary>
public class UpdateServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "nl_upd_" + Guid.NewGuid().ToString("N"));

    public UpdateServiceTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }

        // Nothing here owns a finalizer; the suppression is the shape the analyzer requires.
        GC.SuppressFinalize(this);
    }

    private string Path_(params string[] parts) => Path.Combine(new[] { _root }.Concat(parts).ToArray());

    // ---- release parsing -----------------------------------------------------------------------------------

    private static JsonElement Release(string tag, params (string Name, string? Digest)[] assets)
    {
        var assetJson = string.Join(",", assets.Select(a =>
        {
            var digest = a.Digest == null ? "" : $",\"digest\":\"{a.Digest}\"";
            return $"{{\"name\":\"{a.Name}\",\"size\":1234,\"browser_download_url\":\"https://github.com/canerztk8/NitroLite/releases/download/v1.2.0/{a.Name}\"{digest}}}";
        }));
        var json = $"{{\"tag_name\":\"{tag}\",\"assets\":[{assetJson}]}}";
        return JsonElement.Parse(json);
    }

    [Fact]
    public void ParseRelease_NewerVersionWithDigest_IsAccepted()
    {
        var info = UpdateService.ParseRelease(
            Release("v1.2.0", ("NitroLite-v1.2.0-win-x64.zip", "sha256:ABCDEF")), new Version(1, 1, 0));

        Assert.NotNull(info);
        Assert.Equal("v1.2.0", info!.DisplayVersion);
        Assert.Equal("NitroLite-v1.2.0-win-x64.zip", info.AssetName);
        Assert.Equal("abcdef", info.Sha256);
        Assert.Equal(1234, info.SizeBytes);
    }

    [Fact]
    public void ParseRelease_SameOrOlderVersion_IsIgnored()
    {
        var release = Release("v1.1.0", ("NitroLite-v1.1.0-win-x64.zip", "sha256:aa"));
        Assert.Null(UpdateService.ParseRelease(release, new Version(1, 1, 0)));
        Assert.Null(UpdateService.ParseRelease(release, new Version(1, 2, 0)));
    }

    [Fact]
    public void ParseRelease_WithoutAPublishedDigest_StillReportsTheUpdateButWithNoHash()
    {
        // The caller refuses to install without a hash; parsing must not hide the release, or the user would never
        // learn that a new version exists.
        var info = UpdateService.ParseRelease(
            Release("v1.2.0", ("NitroLite-v1.2.0-win-x64.zip", null)), new Version(1, 1, 0));

        Assert.NotNull(info);
        Assert.Null(info!.Sha256);
    }

    [Fact]
    public void ParseRelease_IgnoresAssetsForOtherPlatforms()
    {
        var info = UpdateService.ParseRelease(
            Release("v1.2.0", ("NitroLite-v1.2.0-win-arm64.zip", "sha256:aa"), ("NitroLite-v1.2.0-win-x64.zip", "sha256:bb")),
            new Version(1, 1, 0));

        Assert.Equal("NitroLite-v1.2.0-win-x64.zip", info!.AssetName);
        Assert.Equal("bb", info.Sha256);
    }

    [Fact]
    public void ParseRelease_WithoutAPackageForThisPlatform_IsIgnored()
    {
        Assert.Null(UpdateService.ParseRelease(
            Release("v1.2.0", ("NitroLite-v1.2.0-win-arm64.zip", "sha256:aa")), new Version(1, 1, 0)));
    }

    [Fact]
    public void ParseRelease_MalformedPayload_IsIgnoredRatherThanThrowing()
    {
        Assert.Null(UpdateService.ParseRelease(JsonElement.Parse("{}"), new Version(1, 0, 0)));
        Assert.Null(UpdateService.ParseRelease(JsonElement.Parse("[]"), new Version(1, 0, 0)));
        Assert.Null(UpdateService.ParseRelease(
            JsonElement.Parse("{\"tag_name\":\"not-a-version\",\"assets\":[]}"), new Version(1, 0, 0)));
    }

    [Theory]
    [InlineData("v1.2.0", 1, 2, 0)]
    [InlineData("1.2.0", 1, 2, 0)]
    [InlineData("V1.2", 1, 2, 0)]
    [InlineData("v1.2.0.0", 1, 2, 0)]
    [InlineData(" v1.3.1 ", 1, 3, 1)]
    public void TryParseTag_AcceptsTheShapesGitHubUses(string tag, int major, int minor, int build)
    {
        Assert.True(UpdateService.TryParseTag(tag, out var version));
        Assert.Equal(new Version(major, minor, build), version);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("latest")]
    [InlineData("v")]
    [InlineData("v1.2.0-beta")]
    public void TryParseTag_RejectsAnythingElse(string tag) =>
        Assert.False(UpdateService.TryParseTag(tag, out _));

    // ---- digest --------------------------------------------------------------------------------------------

    [Fact]
    public void VerifyDigest_MatchesThePublishedHashCaseInsensitively()
    {
        var file = Path_("pkg.zip");
        File.WriteAllText(file, "package");
        var sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant();

        Assert.True(UpdateService.VerifyDigest(file, sha));
        Assert.True(UpdateService.VerifyDigest(file, sha.ToUpperInvariant()));
        Assert.True(UpdateService.VerifyDigest(file, "  " + sha + "  "));
    }

    [Fact]
    public void VerifyDigest_RejectsAWrongOrMissingHash()
    {
        var file = Path_("pkg.zip");
        File.WriteAllText(file, "package");

        Assert.False(UpdateService.VerifyDigest(file, new string('0', 64)));
        Assert.False(UpdateService.VerifyDigest(file, null));
        Assert.False(UpdateService.VerifyDigest(file, ""));
        Assert.False(UpdateService.VerifyDigest(Path_("missing.zip"), new string('0', 64)));
    }

    // ---- extraction ----------------------------------------------------------------------------------------

    /// <summary>Builds a zip shaped exactly like scripts/publish-release.ps1 produces.</summary>
    private string BuildPackage(string? extraEntry = null)
    {
        var zip = Path_("NitroLite-v1.2.0-win-x64.zip");
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);

        void Add(string name, string content)
        {
            var entry = archive.CreateEntry(name);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(content);
        }

        Add("NitroLite/NitroLite.exe", "new exe");
        Add("NitroLite/LICENSE", "MIT");
        if (extraEntry != null) Add(extraEntry, "surprise");
        return zip;
    }

    [Fact]
    public void ExtractToStaging_KeepsTheReleaseLayout()
    {
        var staging = UpdateService.ExtractToStaging(BuildPackage());
        try
        {
            Assert.True(File.Exists(Path.Combine(staging, "NitroLite.exe")));
            Assert.True(File.Exists(Path.Combine(staging, "LICENSE")));
            Assert.Equal("new exe", File.ReadAllText(Path.Combine(staging, "NitroLite.exe")));
        }
        finally { UpdateService.CleanUp(staging); }
    }

    [Fact]
    public void ExtractToStaging_AcceptsBackslashEntryNames()
    {
        // Compress-Archive under Windows PowerShell writes "NitroLite\NitroLite.exe", while PowerShell 7 writes
        // forward slashes. The release script runs under either, so both shapes have to extract.
        var zip = Path_("backslash.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            foreach (var name in new[]
                     {
                         @"NitroLite\NitroLite.exe",
                         @"NitroLite\LICENSE"
                     })
            {
                var entry = archive.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open());
                writer.Write(name);
            }
        }

        var staging = UpdateService.ExtractToStaging(zip);
        try
        {
            Assert.True(File.Exists(Path.Combine(staging, "NitroLite.exe")));
            Assert.True(File.Exists(Path.Combine(staging, "LICENSE")));
        }
        finally { UpdateService.CleanUp(staging); }
    }

    [Fact]
    public void ExtractToStaging_RefusesAFileTheReleaseNeverContains()
    {
        var ex = Assert.Throws<InvalidDataException>(() =>
            UpdateService.ExtractToStaging(BuildPackage("NitroLite/evil.dll")));
        Assert.Contains("evil.dll", ex.Message);
    }

    [Fact]
    public void ExtractToStaging_RefusesAPackageWithoutTheExecutable()
    {
        var zip = Path_("empty.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("NitroLite/LICENSE");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("MIT");
        }

        Assert.Throws<InvalidDataException>(() => UpdateService.ExtractToStaging(zip));
    }

    [Fact]
    public void ExtractToStaging_IgnoresEntriesOutsideThePackageFolder()
    {
        // A zip that carries a second top-level folder must not leak it into the staging area.
        var staging = UpdateService.ExtractToStaging(BuildPackage("Other/readme.txt"));
        try
        {
            Assert.False(Directory.Exists(Path.Combine(staging, "Other")));
        }
        finally { UpdateService.CleanUp(staging); }
    }

    [ReleasePackageFact]
    public void ExtractToStaging_AcceptsTheRealReleasePackage()
    {
        // The archive the release script actually produced, not a hand-built one.
        var package = ReleasePackage.Find();
        Assert.NotNull(package);

        var staging = UpdateService.ExtractToStaging(package!);
        try
        {
            foreach (var required in UpdateService.PackageFiles)
                Assert.True(File.Exists(Path.Combine(staging, required)), $"{required} was not extracted");

            // Nothing else may appear: the allowlist is the whole point.
            var extracted = Directory.GetFiles(staging, "*", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(staging, file).Replace('\\', '/'))
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(UpdateService.PackageFiles.OrderBy(name => name, StringComparer.Ordinal).ToArray(), extracted);
        }
        finally { UpdateService.CleanUp(staging); }
    }

    [ReleasePackageFact]
    public void FullUpdateFlow_TakesTheRealPackageIntoAnEmptyInstallFolder()
    {
        var package = ReleasePackage.Find();
        Assert.NotNull(package);

        var staging = UpdateService.ExtractToStaging(package!);
        var install = Path_("install-e2e");
        Directory.CreateDirectory(install);
        try
        {
            var target = UpdateService.InstallFromStaging(staging, install);

            Assert.Equal(Path.Combine(install, "NitroLite.exe"), target);
            foreach (var relative in UpdateService.PackageFiles)
            {
                var path = Path.Combine(install, relative.Replace('/', Path.DirectorySeparatorChar));
                Assert.True(File.Exists(path), $"{relative} was not installed");
                Assert.True(new FileInfo(path).Length > 0, $"{relative} is empty");
            }

            // The installed executable is the one the package carried, not a truncated copy.
            Assert.Equal(
                new FileInfo(Path.Combine(staging, "NitroLite.exe")).Length,
                new FileInfo(target).Length);

            // A successful install leaves no temporary files behind.
            Assert.Empty(Directory.GetFiles(install, "*.new", SearchOption.AllDirectories));
            Assert.Empty(Directory.GetFiles(install, "*.old", SearchOption.AllDirectories));
        }
        finally
        {
            UpdateService.CleanUp(staging);
            UpdateService.CleanUp(install);
        }
    }

    // ---- install -------------------------------------------------------------------------------------------

    private string InstallFolder()
    {
        var install = Path_("install");
        Directory.CreateDirectory(install);
        File.WriteAllText(Path.Combine(install, "NitroLite.exe"), "old exe");
        return install;
    }
    private string StagingFolder(string exeContent = "new exe")
    {
        // InstallFromStaging only accepts a folder this class created: under the temp directory and named
        // NitroLite-stage-*, so a wrong path cannot copy arbitrary files over the install folder.
        var staging = Path_("NitroLite-stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        File.WriteAllText(Path.Combine(staging, "NitroLite.exe"), exeContent);
        File.WriteAllText(Path.Combine(staging, "LICENSE"), "MIT");
        return staging;
    }

    [Fact]
    public void InstallFromStaging_ReplacesTheExecutableAndKeepsTheOldOne()
    {
        var install = InstallFolder();
        var target = UpdateService.InstallFromStaging(StagingFolder(), install);

        Assert.Equal(Path.Combine(install, "NitroLite.exe"), target);
        Assert.Equal("new exe", File.ReadAllText(target));
        Assert.Equal("old exe", File.ReadAllText(target + ".old"));
    }

    [Fact]
    public void InstallFromStaging_ABackupThatCannotBeDeleted_IsMovedAside_AndTheUpdateStillInstalls()
    {
        // What an AN17-51 hit: the previous update's NitroLite.exe.old was still the image of a running process, so it
        // could be renamed but not deleted, and every later update failed with "the file already exists". A
        // read-only file behaves the same way for these two calls.
        var install = InstallFolder();
        var locked = Path.Combine(install, "NitroLite.exe.old");
        File.WriteAllText(locked, "the build before");
        File.SetAttributes(locked, FileAttributes.ReadOnly);
        try
        {
            var target = UpdateService.InstallFromStaging(StagingFolder(), install);

            Assert.Equal("new exe", File.ReadAllText(target));
            Assert.Equal("old exe", File.ReadAllText(target + ".old"));
            var stale = Assert.Single(Directory.GetFiles(install, "NitroLite.exe.old-stale-*"));
            Assert.Equal("the build before", File.ReadAllText(stale));
        }
        finally
        {
            foreach (var file in Directory.GetFiles(install)) File.SetAttributes(file, FileAttributes.Normal);
        }
    }

    [Fact]
    public void Recovery_SweepsTheBackupsAnUpdateMovedAside()
    {
        var install = InstallFolder();
        var stale = Path.Combine(install, "NitroLite.exe.old-stale-1a2b3c4d");
        File.WriteAllText(stale, "the build before");

        var report = UpdateService.RecoverInterruptedUpdate(install);

        Assert.False(File.Exists(stale));
        Assert.Contains(stale, report.Removed);
    }

    [Fact]
    public void InstallFromStaging_RecreatesTheLicenceFile()
    {
        var install = InstallFolder();
        UpdateService.InstallFromStaging(StagingFolder(), install);

        Assert.True(File.Exists(Path.Combine(install, "LICENSE")));
    }

    [Fact]
    public void InstallFromStaging_PutsTheOldExecutableBackWhenTheCopyFails()
    {
        var install = InstallFolder();
        var staging = StagingFolder();

        // A directory where the staged executable should be makes the copy fail after the running exe was renamed.
        File.Delete(Path.Combine(staging, "NitroLite.exe"));
        Directory.CreateDirectory(Path.Combine(staging, "NitroLite.exe"));

        Assert.ThrowsAny<Exception>(() => UpdateService.InstallFromStaging(staging, install));

        Assert.Equal("old exe", File.ReadAllText(Path.Combine(install, "NitroLite.exe")));
        Assert.False(File.Exists(Path.Combine(install, "NitroLite.exe.old")));
    }

    [Fact]
    public void InstallFromStaging_ReplacesAStaleBackupFromAnEarlierUpdate()
    {
        var install = InstallFolder();
        File.WriteAllText(Path.Combine(install, "NitroLite.exe.old"), "ancient");

        UpdateService.InstallFromStaging(StagingFolder(), install);

        Assert.Equal("old exe", File.ReadAllText(Path.Combine(install, "NitroLite.exe.old")));
    }

    [Fact]
    public void InstallFromStaging_LeavesTheInstallFolderUntouchedWhenPreparationFails()
    {
        var install = InstallFolder();
        File.WriteAllText(Path.Combine(install, "LICENSE"), "old licence");

        var staging = StagingFolder();
        Directory.CreateDirectory(Path.Combine(staging, "tools"));
        File.WriteAllText(Path.Combine(staging, "tools", "WinMemoryCleaner.exe"), "cleaner");

        // A file where the package needs a folder makes the prepare phase fail.
        File.WriteAllText(Path.Combine(install, "tools"), "not a folder");

        Assert.ThrowsAny<Exception>(() => UpdateService.InstallFromStaging(staging, install));

        Assert.Equal("old exe", File.ReadAllText(Path.Combine(install, "NitroLite.exe")));
        Assert.Equal("old licence", File.ReadAllText(Path.Combine(install, "LICENSE")));
        Assert.False(File.Exists(Path.Combine(install, "NitroLite.exe.old")));
        Assert.Empty(Directory.GetFiles(install, "*.new", SearchOption.AllDirectories));
    }

    [Fact]
    public void InstallFromStaging_RollsBackTheFilesItAlreadySwapped()
    {
        var install = InstallFolder();
        File.WriteAllText(Path.Combine(install, "LICENSE"), "old licence");

        // A directory where the package wants to write LICENSE makes the commit phase fail after the executable
        // has already been swapped in.
        File.Delete(Path.Combine(install, "LICENSE"));
        Directory.CreateDirectory(Path.Combine(install, "LICENSE"));

        Assert.ThrowsAny<Exception>(() => UpdateService.InstallFromStaging(StagingFolder(), install));

        Assert.Equal("old exe", File.ReadAllText(Path.Combine(install, "NitroLite.exe")));
        Assert.False(File.Exists(Path.Combine(install, "NitroLite.exe.old")));
        Assert.Empty(Directory.GetFiles(install, "*.new", SearchOption.AllDirectories));
    }

    [Fact]
    public void InstallFromStaging_LeavesNoTemporaryFilesBehind()
    {
        var install = InstallFolder();
        UpdateService.InstallFromStaging(StagingFolder(), install);

        Assert.Empty(Directory.GetFiles(install, "*.new", SearchOption.AllDirectories));
        // The executable's backup is the one file that must stay: this process is still running from it.
        Assert.Equal(
            new[] { Path.Combine(install, "NitroLite.exe.old") },
            Directory.GetFiles(install, "*.old", SearchOption.AllDirectories));
    }

    // ---- download ------------------------------------------------------------------------------------------

    /// <summary>
    /// A one-shot HTTP server on loopback. A raw socket is used instead of HttpListener because HttpListener needs a
    /// URL reservation on Windows, which a test run does not have. Internal so the redirect tests in
    /// <c>NetworkAndLinuxHardeningTests</c> can use the same server.
    /// </summary>
    /// <remarks>
    /// <para>
    /// With a <paramref name="redirectLocation"/> the server answers the first request with <c>302 Found</c> and that
    /// <c>Location</c>, and the request that follows with the body: the shape of a download that is redirected once.
    /// The server only listens on 127.0.0.1, so a redirect to another address is one the client has to refuse before
    /// it connects — which is what the host check at every hop is for.
    /// </para>
    /// </remarks>
    /// <param name="body">The package the server answers with.</param>
    /// <param name="truncate">True answers with half the body and a Content-Length of the whole, as a dropped
    /// connection does.</param>
    /// <param name="redirectLocation">The <c>Location</c> of the redirect answered to the first request, or null to
    /// answer every request with the body.</param>
    internal sealed class TinyHttpServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Task _serve;
        private readonly byte[] _body;
        private readonly bool _truncate;
        private readonly string? _redirectLocation;

        public TinyHttpServer(byte[] body, bool truncate = false, string? redirectLocation = null)
        {
            _body = body;
            _truncate = truncate;
            _redirectLocation = redirectLocation;
            _listener.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/NitroLite-v1.2.0-win-x64.zip";
            _serve = Task.Run(ServeAsync);
        }

        public string Url { get; }

        /// <summary>How many requests have been answered so far, so a test can tell that none was made.</summary>
        public int Requests { get; private set; }

        private async Task ServeAsync()
        {
            try
            {
                // One request for the body; with a redirect, one more for the request it leads to.
                for (var request = 0; request < (_redirectLocation == null ? 1 : 2); request++)
                {
                    if (!await AnswerAsync(request == 0 && _redirectLocation != null).ConfigureAwait(false)) return;
                }
            }
            catch
            {
                // The client hanging up, or the listener being stopped under a pending accept, is the normal end.
            }
        }

        /// <summary>Answers one request. False when no request arrived.</summary>
        private async Task<bool> AnswerAsync(bool redirect)
        {
            using var client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
            using var stream = client.GetStream();

            var buffer = new byte[4096];
            var head = new StringBuilder();
            while (!head.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                var read = await stream.ReadAsync(buffer).ConfigureAwait(false);
                if (read == 0) return false;
                head.Append(Encoding.ASCII.GetString(buffer, 0, read));
            }

            Requests++;
            var response = redirect
                ? $"HTTP/1.1 302 Found\r\nLocation: {_redirectLocation}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                : $"HTTP/1.1 200 OK\r\nContent-Length: {_body.Length}\r\nContent-Type: application/zip\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response)).ConfigureAwait(false);
            if (redirect) return true;

            var payload = _truncate ? _body.AsSpan(0, _body.Length / 2).ToArray() : _body;
            await stream.WriteAsync(payload).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
            return true;
        }

        public void Dispose()
        {
            try { _listener.Stop(); } catch { }
            try { _serve.Wait(TimeSpan.FromSeconds(5)); } catch { }
        }
    }

    private sealed class CollectingProgress : IProgress<double>
    {
        public List<double> Values { get; } = new();
        public void Report(double value) => Values.Add(value);
    }

    /// <summary>
    /// The loopback server stands in for GitHub, so the host check is replaced for these three tests. The production
    /// allowlist is exercised on its own in <c>PerformanceAndHardeningTests</c>; widening it here would mean the
    /// download path could never be tested without a network.
    /// </summary>
    private static Task<string> DownloadFromLoopback(string url, long size, IProgress<double>? progress = null) =>
        UpdateService.DownloadAsync(url, size, progress, _ => true, CancellationToken.None);

    [Fact]
    public async Task DownloadAsync_WritesThePackageAndReportsProgress()
    {
        var payload = File.ReadAllBytes(BuildPackage());
        using var server = new TinyHttpServer(payload);
        var progress = new CollectingProgress();

        var file = await DownloadFromLoopback(server.Url, payload.Length, progress);
        try
        {
            Assert.True(File.Exists(file));
            Assert.Equal(payload, File.ReadAllBytes(file));
            Assert.NotEmpty(progress.Values);
            Assert.All(progress.Values, value => Assert.InRange(value, 0, 1));
            Assert.Equal(1.0, progress.Values[^1], 3);
        }
        finally { UpdateService.CleanUp(file); }
    }

    [Fact]
    public async Task DownloadAsync_LeavesNoTemporaryFileWhenTheResponseIsCutShort()
    {
        var payload = File.ReadAllBytes(BuildPackage());
        using var server = new TinyHttpServer(payload, truncate: true);

        // A private temp folder: the download writes its temporary file where Path.GetTempPath points, so this test no
        // longer counts every other run's leftovers.
        using var temp = new ScopedTempRoot();
        var before = temp.Files("NitroLite-update-*.zip").Length;
        await Assert.ThrowsAnyAsync<Exception>(() => DownloadFromLoopback(server.Url, payload.Length));
        var after = temp.Files("NitroLite-update-*.zip").Length;

        Assert.Equal(before, after);
    }

    [Fact]
    public async Task DownloadAsync_ThrowsWhenTheServerRefuses()
    {
        // Nothing is listening on this port, so the request fails before a file is created.
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        await Assert.ThrowsAnyAsync<Exception>(() =>
            DownloadFromLoopback($"http://127.0.0.1:{port}/pkg.zip", 10));
    }

    [Fact]
    public void CleanUpPreviousVersion_RemovesTheLeftoverExecutableAndNeverThrows()
    {
        var leftover = Path.Combine(AppContext.BaseDirectory, "NitroLite.exe.old");
        File.WriteAllText(leftover, "previous build");

        UpdateService.CleanUpPreviousVersion();
        Assert.False(File.Exists(leftover));

        // Nothing to delete is not an error.
        UpdateService.CleanUpPreviousVersion();
    }

    [Fact]
    public void CleanUpPreviousVersion_SweepsEveryPackageFileButNothingElse()
    {
        var stale = new List<string>();
        foreach (var relative in UpdateService.PackageFiles)
        {
            var path = Path.Combine(AppContext.BaseDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            foreach (var suffix in new[] { ".old", ".new" })
            {
                File.WriteAllText(path + suffix, "stale");
                stale.Add(path + suffix);
            }
        }

        // A user file that happens to end in .old must survive the sweep.
        var userFile = Path.Combine(AppContext.BaseDirectory, "my-notes.old");
        File.WriteAllText(userFile, "keep me");

        try
        {
            UpdateService.CleanUpPreviousVersion();

            Assert.All(stale, path => Assert.False(File.Exists(path), path));
            Assert.True(File.Exists(userFile));
        }
        finally
        {
            foreach (var path in stale) { try { File.Delete(path); } catch { } }
            try { File.Delete(userFile); } catch { }
        }
    }

    // ---- issue report --------------------------------------------------------------------------------------

    [Fact]
    public void BuildIssueBody_CarriesTheFourFactsAndNothingThatIdentifiesTheUser()
    {
        string original = Loc.Language;
        try
        {
            Loc.SetLanguage("en");
            var body = UpdateService.BuildIssueBody("v1.2.0", "Microsoft Windows 11 Pro", "Acer Nitro AN515-58", "Deutsch");

            Assert.Contains("NitroLite: v1.2.0", body);
            Assert.Contains("Windows: Microsoft Windows 11 Pro", body);
            Assert.Contains("Laptop: Acer Nitro AN515-58", body);
            Assert.Contains("Language: Deutsch", body);
            Assert.Contains("**What happened**", body);
            Assert.Contains("**Steps to reproduce**", body);
            Assert.DoesNotContain(Environment.UserName, body);
        }
        finally { Loc.SetLanguage(original); }
    }

    [Theory]
    [InlineData("tr", "Ne oldu", "Dizüstü")]
    [InlineData("en", "What happened", "Laptop")]
    [InlineData("de", "Was ist passiert", "Notebook")]
    [InlineData("es", "Qué ocurrió", "Portátil")]
    [InlineData("ru", "Что произошло", "Ноутбук")]
    [InlineData("pt-BR", "O que aconteceu", "Notebook")]
    [InlineData("pt-PT", "O que aconteceu", "Portátil")]
    [InlineData("hi", "क्या हुआ", "लैपटॉप")]
    [InlineData("id", "Apa yang terjadi", "Laptop")]
    [InlineData("zh", "发生了什么", "笔记本电脑")]
    public void BuildIssueBody_FollowsTheSelectedLanguage(string code, string happened, string laptop)
    {
        // The person filing the report is the one reading the prefilled page, so its labels follow their language.
        string original = Loc.Language;
        try
        {
            Loc.SetLanguage(code);
            var body = UpdateService.BuildIssueBody("v1.2.0", "Windows 11", "Acer Nitro AN515-58", "Deutsch");

            Assert.Contains($"**{happened}**", body);
            Assert.Contains($"{laptop}: Acer Nitro AN515-58", body);
            Assert.Contains("NitroLite: v1.2.0", body);
            Assert.Contains("Windows: Windows 11", body);
            if (code != "en") Assert.DoesNotContain("**What happened**", body);
        }
        finally { Loc.SetLanguage(original); }
    }

    [Fact]
    public void BuildIssueUrl_EscapesTheTitleAndBody()
    {
        var url = UpdateService.BuildIssueUrl("NitroLite hata bildirimi", "line one\nline two & more");

        Assert.StartsWith(UpdateService.NewIssueUrl + "?title=", url);
        Assert.Contains("%0A", url);
        Assert.Contains("%26", url);
        Assert.DoesNotContain("\n", url);
    }

    [Fact]
    public void GetMachineModel_NeverReturnsAnEmptyString()
    {
        Assert.False(string.IsNullOrWhiteSpace(UpdateService.GetMachineModel()));
    }

    // ---- version -------------------------------------------------------------------------------------------

    [Fact]
    public void CurrentVersionText_IsTheVersionTheBuildReports()
    {
        var version = UpdateService.CurrentVersion;
        var expected = version.Build > 0
            ? $"v{version.Major}.{version.Minor}.{version.Build}"
            : $"v{version.Major}.{version.Minor}";
        Assert.Equal(expected, UpdateService.CurrentVersionText);
    }

    [Fact]
    public void PackageFiles_MatchWhatTheReleaseScriptProduces()
    {
        // scripts/publish-release.ps1 throws on any other file, so this list and that script must agree.
        Assert.Equal(
            new[]
            {
                "NitroLite.exe",
                "LICENSE",
                "THIRD-PARTY-NOTICES.md",
                "tools/WinMemoryCleaner.exe",
                "tools/WinMemoryCleaner-LICENSE.txt",
                "tools/WinMemoryCleaner-source.zip"
            },
            UpdateService.PackageFiles);
    }
}
