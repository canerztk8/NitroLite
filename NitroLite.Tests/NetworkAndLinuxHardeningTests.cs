using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO.Compression;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Wmi;
using NitroLite.Core.Hardware.Diagnostics;
using NitroLite.Desktop.ViewModels;
using NitroLite.Windows;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// Audit package D and E: the network edge (the downloaded model table and the update download), the Windows install
/// line, the Linux root helper, and the two small resource leaks. Nothing here touches the network, the hardware or
/// a privileged process: the loopback server stands in for GitHub and the helper's admission rule is tested as the
/// pure function it was split into.
/// </summary>
public class NetworkAndLinuxHardeningTests
{
    // ---- SEC-32: the downloaded table and the "verified" flag ---------------------------------------------

    /// <summary>
    /// A downloaded record carrying the id and the sensor ids of the embedded table's one measured layout. The
    /// record's match block is the parameter: that is the part a download must not be able to widen. The fan ceilings
    /// default to the numbers the embedded record was measured with; <paramref name="maxFanRpm"/> replaces that block,
    /// and null leaves it out so the record falls back to the parser's default.
    /// </summary>
    private static string VerifiedRemote(string match, int cpuTemp = 1,
        string? maxFanRpm = """{ "cpu": 6200, "gpu": 6000 }""")
    {
        // Appended after the sensor record, so that leaving the block out means a record without the block and not a
        // record with a stray comma before the closing brace.
        var rpm = maxFanRpm == null ? "" : $",\n          \"maxFanRpm\": {maxFanRpm}";
        return $$"""
    {
      "schemaVersion": 1,
      "profiles": [
        {
          "id": "nitro-16-an16-41",
          "match": {{match}},
          "sensors": { "cpuTempSensor": {{cpuTemp}}, "cpuFanRpmSensor": 2, "sys1TempSensor": 3, "gpuFanRpmSensor": 6, "gpuTempSensor": 10, "verified": true, "supported": true }{{rpm}}
        }
      ]
    }
    """;
    }

    private static DeviceIdentity Machine(string modelCode) => new()
    {
        Manufacturer = "Acer",
        Model = "Nitro " + modelCode,
        ModelCode = modelCode,
        IsAcer = true
    };

    [Fact]
    public void TheEmbeddedTableHasTheOneVerifiedRecordTheseTestsRelyOn()
    {
        // The rules below are relative to the embedded record. If the shipped table stops carrying exactly one
        // verified record, or that record stops claiming AN16-41 by model code, the fixtures above describe a table
        // that no longer exists and the tests would pass for the wrong reason.
        var catalog = ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null, out _);

        var verified = catalog.Profiles.Where(p => p.Source == ProfileCatalog.EmbeddedOrigin && p.Sensors.Verified).ToList();
        var record = Assert.Single(verified);
        Assert.Equal("nitro-16-an16-41", record.Id);
        Assert.Contains("AN16-41", record.ModelCodes);

        // The fan ceilings the fixture above copies. A verified record has to carry the measured numbers unchanged,
        // so the fixture has to start from them; if the table's measured ceilings change, the tests below would
        // describe a record that no longer exists and would pass for the wrong reason.
        Assert.Equal(6200, record.MaxCpuFanRpm);
        Assert.Equal(6000, record.MaxGpuFanRpm);
    }

    [Fact]
    public void RemoteProfile_WithOneModelCodeTooMany_IsNotVerifiedForAnyModelItNames()
    {
        var catalog = ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null,
            VerifiedRemote("""{ "modelCodes": [ "AN16-41", "AN16-42" ] }"""), out var rejections);

        Assert.Empty(rejections);

        // The added code is the whole attack. A verified layout skips the live sensor probe, so a machine whose
        // firmware answers a different sensor on id 1 would be treated as measured, and a fan curve would be driven
        // by a reading nobody took on that model.
        var added = catalog.Match(Machine("AN16-42"));
        Assert.Equal("nitro-16-an16-41", added.Id);
        Assert.Equal("exact model", added.MatchBasis);
        Assert.Equal(ProfileCatalog.RemoteOrigin, added.Source);
        Assert.False(added.Sensors.Verified);

        // The record loses the flag as a whole. The measured model is probed too, rather than trusted on the
        // strength of a record somebody edited after the measurement.
        var measured = catalog.Match(Machine("AN16-41"));
        Assert.Equal(ProfileCatalog.RemoteOrigin, measured.Source);
        Assert.False(measured.Sensors.Verified);
    }

    [Theory]
    [InlineData("""{ "modelCodes": [ "AN16-41", "AN16-42" ] }""", "AN16-41")]
    [InlineData("""{ "modelCodes": [ "AN16-42" ] }""", "AN16-42")]
    [InlineData("""{ "modelCodes": [ "AN16-41" ], "familyPatterns": [ "Nitro 16", "Nitro 5" ] }""", "AN16-41")]
    [InlineData("""{ "modelCodes": [ "AN16-41" ], "boardPatterns": [ "SomewhereElse" ] }""", "AN16-41")]
    public void RemoteProfile_ThatClaimsAMachineTheEmbeddedRecordDoesNot_LosesVerified(string match, string modelCode)
    {
        // The embedded record claims AN16-41 by model code and "Nitro 16" by family. A download may repeat that
        // record, but it may not stretch it over a machine nobody measured while keeping the flag that skips the
        // live sensor probe.
        var catalog = ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null, VerifiedRemote(match), out var rejections);

        Assert.Empty(rejections);
        var profile = catalog.Match(Machine(modelCode));
        Assert.Equal("nitro-16-an16-41", profile.Id);
        Assert.Equal(ProfileCatalog.RemoteOrigin, profile.Source);
        Assert.False(profile.Sensors.Verified);
    }

    [Fact]
    public void RemoteProfile_ThatTurnsTheMeasuredRecordIntoACatchAll_IsNotVerifiedForAnyMachine()
    {
        // The widest stretch there is: the same id and sensor ids, plus anyAcer. The catch-all is what every Acer
        // machine no record names falls back to, so a verified catch-all would skip the sensor probe on all of them.
        var catalog = ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null,
            VerifiedRemote("""{ "modelCodes": [ "AN16-41" ], "anyAcer": true }"""), out var rejections);

        Assert.Empty(rejections);
        var profile = catalog.Match(Machine("AN99-99"));
        Assert.Equal("nitro-16-an16-41", profile.Id);
        Assert.Equal("generic Acer", profile.MatchBasis);
        Assert.Equal(ProfileCatalog.RemoteOrigin, profile.Source);
        Assert.False(profile.Sensors.Verified);
    }

    [Theory]
    [InlineData("""{ "cpu": 6200, "gpu": 6400 }""")]
    [InlineData("""{ "cpu": 6800, "gpu": 6000 }""")]
    public void RemoteProfile_ThatChangesTheMeasuredFanCeiling_LosesVerified(string maxFanRpm)
    {
        // The ceilings are measurements as well: whoever wrote the embedded record counted the highest real speed on
        // this machine and nothing else is that number. A decoded fan reading above the ceiling is treated as a decode
        // error, and the Linux build derives the reported speed from it, so a record that keeps "verified" and moves
        // the ceiling moves a number the measurement produced - one field over from the sensor ids.
        var catalog = ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null,
            VerifiedRemote("""{ "modelCodes": [ "AN16-41" ], "familyPatterns": [ "Nitro 16" ] }""", maxFanRpm: maxFanRpm),
            out var rejections);

        Assert.Empty(rejections);
        var profile = catalog.Match(Machine("AN16-41"));
        Assert.Equal("nitro-16-an16-41", profile.Id);
        Assert.Equal(ProfileCatalog.RemoteOrigin, profile.Source);
        Assert.False(profile.Sensors.Verified);
    }

    [Fact]
    public void RemoteProfile_ThatLeavesTheMeasuredFanCeilingsOut_LosesVerified()
    {
        // Leaving the block out is not the same numbers: the parser fills in 7000 RPM, which is a number nobody
        // measured on this machine. The copy is not the embedded record any more, so it is probed like any other
        // record. This is the case that has to fail closed: the default is the number that hides a decode error.
        var catalog = ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null,
            VerifiedRemote("""{ "modelCodes": [ "AN16-41" ], "familyPatterns": [ "Nitro 16" ] }""", maxFanRpm: null),
            out var rejections);

        Assert.Empty(rejections);
        var profile = catalog.Match(Machine("AN16-41"));
        Assert.Equal(ProfileCatalog.RemoteOrigin, profile.Source);
        Assert.Equal(7000, profile.MaxCpuFanRpm);
        Assert.Equal(7000, profile.MaxGpuFanRpm);
        Assert.False(profile.Sensors.Verified);
    }

    [Fact]
    public void RemoteProfile_WithTheEmbeddedRecordsOwnMatchRules_KeepsVerified()
    {
        // The published table is the document the binary embeds, so an unchanged record has to arrive intact: same
        // sensor ids, same fan ceilings, same match rules. It is the other half of the measurement tests above, and
        // the fixture carries the embedded record's own 6200/6000 RPM ceilings for exactly that reason. The family
        // pattern the embedded record already carries widens nothing: a family hit never reports the layout as
        // verified in the first place.
        var catalog = ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null,
            VerifiedRemote("""{ "modelCodes": [ "AN16-41" ], "familyPatterns": [ "Nitro 16" ] }"""), out var rejections);

        Assert.Empty(rejections);
        var profile = catalog.Match(Machine("AN16-41"));
        Assert.Equal(ProfileCatalog.RemoteOrigin, profile.Source);
        Assert.True(profile.Sensors.Verified);

        // The family hit it makes possible is still reported as a guess, with no layout attached.
        var byFamily = catalog.Match(new DeviceIdentity
        {
            Manufacturer = "Acer",
            Model = "Nitro AN99-99",
            ModelCode = "AN99-99",
            ModelFamily = "Nitro 16",
            IsAcer = true
        });
        Assert.Equal("nitro-16-an16-41", byFamily.Id);
        Assert.Equal("family or board only", byFamily.MatchBasis);
        Assert.False(byFamily.Sensors.Verified);
    }

    [Fact]
    public void UserProfile_WithOneModelCodeTooMany_LosesVerifiedToo()
    {
        // The user file is held to the same rule as the download: it is not the embedded table either.
        var catalog = ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(),
            VerifiedRemote("""{ "modelCodes": [ "AN16-41", "AN16-42" ] }"""), null, out var rejections);

        Assert.Empty(rejections);
        var profile = catalog.Match(Machine("AN16-42"));
        Assert.Equal(ProfileCatalog.UserOrigin, profile.Source);
        Assert.False(profile.Sensors.Verified);
    }

    [Fact]
    public void UserProfile_ThatChangesTheMeasuredFanCeiling_LosesVerifiedToo()
    {
        // A hand-edited file is held to the measurement rule as well: it is not the embedded table either, and the
        // ceilings it may not move are the same two numbers.
        var catalog = ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(),
            VerifiedRemote("""{ "modelCodes": [ "AN16-41" ] }""", maxFanRpm: """{ "cpu": 6200, "gpu": 7000 }"""), null,
            out var rejections);

        Assert.Empty(rejections);
        var profile = catalog.Match(Machine("AN16-41"));
        Assert.Equal(ProfileCatalog.UserOrigin, profile.Source);
        Assert.False(profile.Sensors.Verified);
    }

    // ---- SEC-39: the package download and its deadlines -----------------------------------------------------

    /// <summary>
    /// A loopback server with a scripted body, for the download deadlines. After the headers it writes each chunk
    /// once its delay has passed, and then it holds the connection open until the client closes it: that is what a
    /// connection looks like after sleep, a network change or a dropped VPN. A raw socket rather than HttpListener,
    /// which needs a URL reservation a test run does not have.
    /// </summary>
    private sealed class ScriptedBodyServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Task _serve;
        private readonly int _declaredLength;
        private readonly (TimeSpan Delay, byte[] Chunk)[] _chunks;

        public ScriptedBodyServer(int declaredLength, params (TimeSpan Delay, byte[] Chunk)[] chunks)
        {
            _declaredLength = declaredLength;
            _chunks = chunks;
            _listener.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/NitroLite-v1.2.0-win-x64.zip";
            _serve = Task.Run(ServeAsync);
        }

        public string Url { get; }

        private async Task ServeAsync()
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                using var stream = client.GetStream();
                if (!await ReadRequestHeadAsync(stream).ConfigureAwait(false)) return;

                var head = $"HTTP/1.1 200 OK\r\nContent-Length: {_declaredLength}\r\nContent-Type: application/zip\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head)).ConfigureAwait(false);

                foreach (var (delay, chunk) in _chunks)
                {
                    if (delay > TimeSpan.Zero) await Task.Delay(delay).ConfigureAwait(false);
                    await stream.WriteAsync(chunk).ConfigureAwait(false);
                }

                await stream.FlushAsync().ConfigureAwait(false);

                // Nothing more is sent and the connection is not closed. The client giving up ends this read.
                await stream.ReadAsync(new byte[1]).ConfigureAwait(false);
            }
            catch
            {
                // The client hanging up is how every test here ends.
            }
        }

        public void Dispose()
        {
            try { _listener.Stop(); } catch { }
            try { _serve.Wait(TimeSpan.FromSeconds(5)); } catch { }
        }
    }

    /// <summary>Reads up to the end of the request head. False when the client closed before it sent one.</summary>
    private static async Task<bool> ReadRequestHeadAsync(NetworkStream stream)
    {
        var buffer = new byte[4096];
        var head = new StringBuilder();
        while (!head.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
        {
            var read = await stream.ReadAsync(buffer).ConfigureAwait(false);
            if (read == 0) return false;
            head.Append(Encoding.ASCII.GetString(buffer, 0, read));
        }

        return true;
    }

    /// <summary>
    /// The temporary files a failed download could leave behind, found by their content. Every other download test
    /// in the suite writes packages into the same folder, so counting the files there would race them.
    /// </summary>
    private static string[] LeftBehind(byte[] content) =>
        Directory.GetFiles(Path.GetTempPath(), "NitroLite-update-*.zip")
            .Where(path =>
            {
                try
                {
                    return File.ReadAllBytes(path).AsSpan().SequenceEqual(content);
                }
                catch (IOException)
                {
                    // A file another test is still writing is not ours.
                    return false;
                }
                catch (UnauthorizedAccessException)
                {
                    return false;
                }
            })
            .ToArray();

    /// <summary>
    /// Waits for the download to finish or fail, and fails the test instead of hanging it when neither happens: a
    /// deadline that quietly stopped firing would otherwise leave the suite waiting forever.
    /// </summary>
    private static async Task SettlesWithinTenSeconds(Task<string> download)
    {
        var completed = await Task.WhenAny(download, Task.Delay(TimeSpan.FromSeconds(10))).ConfigureAwait(false);
        if (completed != download) throw new TimeoutException("The download neither finished nor hit a deadline.");
    }

    [Fact]
    public async Task DownloadAsync_WhenTheBodyStopsArriving_GivesUpAtTheStallDeadlineAndLeavesNoFileBehind()
    {
        // 1,000 of the 100,000 bytes the server promised, and then silence with the connection still open.
        var first = Enumerable.Repeat((byte)0x5A, 1000).ToArray();
        using var server = new ScriptedBodyServer(100_000, (TimeSpan.Zero, first));

        var download = UpdateService.DownloadAsync(
            server.Url, 100_000, null, _ => true,
            stallTimeout: TimeSpan.FromSeconds(1), totalTimeout: TimeSpan.FromSeconds(60), CancellationToken.None);

        await SettlesWithinTenSeconds(download);

        var ex = await Assert.ThrowsAsync<TimeoutException>(() => download);
        Assert.Contains("no data arrived", ex.Message, StringComparison.Ordinal);

        // The partial file is removed with the failed download.
        Assert.Empty(LeftBehind(first));
    }

    [Fact]
    public async Task DownloadAsync_WhileTheBodyKeepsArriving_IsNotStoppedByTheStallDeadline()
    {
        // Ten chunks, each arriving well inside the stall deadline. A download that progresses is a healthy one,
        // however slow, and the deadline must not add up the gaps and refuse it.
        var chunk = Enumerable.Repeat((byte)0xA5, 100).ToArray();
        var chunks = Enumerable.Range(0, 10).Select(_ => (TimeSpan.FromMilliseconds(60), chunk)).ToArray();
        using var server = new ScriptedBodyServer(chunk.Length * chunks.Length, chunks);

        var download = UpdateService.DownloadAsync(
            server.Url, chunk.Length * chunks.Length, null, _ => true,
            stallTimeout: TimeSpan.FromSeconds(1), totalTimeout: TimeSpan.FromSeconds(60), CancellationToken.None);
        await SettlesWithinTenSeconds(download);
        var file = await download;
        try
        {
            Assert.Equal(Enumerable.Repeat(chunk, 10).SelectMany(c => c), File.ReadAllBytes(file));
        }
        finally
        {
            UpdateService.CleanUp(file);
        }
    }

    [Fact]
    public async Task DownloadAsync_WhenTheBodyTricklesForever_GivesUpAtTheTotalDeadline()
    {
        // A byte every few seconds never trips the stall deadline. The total deadline is what ends it.
        var trickle = new byte[10];
        var chunks = Enumerable.Range(0, 500).Select(_ => (TimeSpan.FromMilliseconds(20), trickle)).ToArray();
        using var server = new ScriptedBodyServer(100_000, chunks);

        var download = UpdateService.DownloadAsync(
            server.Url, 100_000, null, _ => true,
            stallTimeout: TimeSpan.FromSeconds(30), totalTimeout: TimeSpan.FromMilliseconds(600), CancellationToken.None);

        await SettlesWithinTenSeconds(download);

        var ex = await Assert.ThrowsAsync<TimeoutException>(() => download);
        Assert.Contains("did not finish within", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DownloadAsync_WhenTheCallerCancels_ReportsTheCancellationAndNotATimeout()
    {
        var first = Enumerable.Repeat((byte)0x3C, 1000).ToArray();
        using var server = new ScriptedBodyServer(100_000, (TimeSpan.Zero, first));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));

        var download = UpdateService.DownloadAsync(
            server.Url, 100_000, null, _ => true,
            stallTimeout: TimeSpan.FromSeconds(30), totalTimeout: TimeSpan.FromSeconds(60), cancellation.Token);

        await SettlesWithinTenSeconds(download);

        // The caller asked for this one, so it is the caller's exception and not a deadline.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
        Assert.Empty(LeftBehind(first));
    }

    [Fact]
    public void DownloadAsync_ProductionDeadlinesAreLongEnoughForARealPackageAndShortEnoughToMatter()
    {
        // A stalled connection is given a minute; a package of a few hundred megabytes is given an hour. A test
        // that needed these shorter would have to change the product's numbers, which is what this pins.
        Assert.True(UpdateService.DownloadStallTimeout >= TimeSpan.FromSeconds(30), $"{UpdateService.DownloadStallTimeout}");
        Assert.True(UpdateService.DownloadTotalTimeout >= TimeSpan.FromMinutes(30), $"{UpdateService.DownloadTotalTimeout}");
        Assert.True(UpdateService.DownloadTotalTimeout > UpdateService.DownloadStallTimeout);
    }

    // ---- SEC-39: the update card's cancel --------------------------------------------------------------

    private static string TempPath(string name) =>
        Path.Combine(Path.GetTempPath(), "nl-netlinux-" + Guid.NewGuid().ToString("N") + "-" + name);

    /// <summary>
    /// An updater whose install waits, like a download that has not finished, and that remembers the token the card
    /// handed it. A cancelled install comes back as <see cref="UpdateInstallResult.CancelledByUser()"/>, the way the real
    /// service answers a cancellation it was asked for.
    /// </summary>
    private sealed class WaitingUpdates : IUpdateService
    {
        public TaskCompletionSource Started { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>The token the view model passed to the install.</summary>
        public CancellationToken Token { get; private set; }

        /// <summary>How many installs were started.</summary>
        public int Attempts { get; private set; }

        public bool IsPackaged => true;
        public string CurrentVersionText => "v1.2.5";
        public string ReleasePageUrl => "https://example.invalid/releases";

        public Task<UpdateCheckResult?> CheckAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<UpdateCheckResult?>(new UpdateCheckResult(
                "v9.9.9", "https://example.invalid/notes", "abc123",
                "https://example.invalid/NitroLite.zip", "NitroLite.zip", 1024));

        public async Task<UpdateInstallResult> InstallAsync(
            UpdateCheckResult result, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
        {
            Token = cancellationToken;
            Attempts++;
            Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return UpdateInstallResult.CancelledByUser();
            }
            return UpdateInstallResult.Fail("unreachable");
        }

        public string ReleaseNotesUrl(UpdateCheckResult? result) => ReleasePageUrl;

        public string BuildIssueBody(string version, string osDescription, string machineModel, string language) => version;

        public string GetMachineModel() => "AN16-41";

        public string BuildIssueUrl(string title, string body) => ReleasePageUrl + "?title=" + title;
    }

    [Fact]
    public async Task UpdateNow_CanBeCancelledFromTheCard_AndTheCardWorksAgainAfterwards()
    {
        // The card started the install with no cancellation token at all, and reported a cancelled download as a
        // failed one. A user who changed their mind had no way out but to wait for the download or kill the app.
        var updates = new WaitingUpdates();
        using var vm = new MainViewModel(new AppSettings(), new Phase3Fakes.StubHardware(), null,
            TempPath("settings.json"), updates: updates);

        await vm.InitializeAsync();
        vm.CheckUpdatesCommand.Execute(null);
        await Phase3Fakes.WaitUntilAsync(() => vm.HasPendingUpdate);
        Assert.False(vm.CancelUpdateCommand.CanExecute(null), "Cancel is offered while nothing is being installed.");

        vm.UpdateNowCommand.Execute(null);
        await updates.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(updates.Token.CanBeCanceled, "The install was started with a token nobody can cancel.");
        Assert.True(vm.IsUpdateInstalling);
        Assert.True(vm.CancelUpdateCommand.CanExecute(null));

        vm.CancelUpdateCommand.Execute(null);

        await Phase3Fakes.WaitUntilAsync(() => vm.UpdateStatus == vm.Labels.UpdateCancelled);
        Assert.True(updates.Token.IsCancellationRequested);
        await Phase3Fakes.WaitUntilAsync(() => !vm.IsUpdateInstalling);
        Assert.False(vm.CancelUpdateCommand.CanExecute(null));

        // The cancelled install is not left behind as "busy": the next attempt is a new install with a token of
        // its own, and it can be cancelled the same way.
        updates.Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.UpdateNowCommand.Execute(null);
        await updates.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, updates.Attempts);

        vm.CancelUpdateCommand.Execute(null);
        await Phase3Fakes.WaitUntilAsync(() => !vm.IsUpdateInstalling);
    }

    // ---- TEST-14 / SEC-39: the install core ---------------------------------------------------------------

    private const string ReleaseZipUrl =
        "https://github.com/canerztk8/NitroLite/releases/download/v9.9.9/NitroLite-v9.9.9-win-x64.zip";

    private static UpdateCheckResult Release(string? digest, string? url = ReleaseZipUrl) =>
        new("v9.9.9", "https://github.com/canerztk8/NitroLite/releases/tag/v9.9.9", digest, url,
            "NitroLite-v9.9.9-win-x64.zip", 4096);

    /// <summary>A zip shaped like the release package: a NitroLite folder with the executable and a LICENSE in it.</summary>
    private static string BuildZip(string executable)
    {
        var zip = TempPath("package.zip");
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
        void Add(string name, string content)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false));
            writer.Write(content);
        }

        Add("NitroLite/NitroLite.exe", executable);
        Add("NitroLite/LICENSE", "MIT");
        return zip;
    }

    private static string DigestOf(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    /// <summary>An install folder with the previous build in it, as the real one always has.</summary>
    private static string InstallFolder()
    {
        var install = TempPath("install");
        Directory.CreateDirectory(install);
        File.WriteAllText(Path.Combine(install, "NitroLite.exe"), "old exe");
        return install;
    }

    /// <summary>Every file in the folder with its content, so "unchanged" compares what is there, not only the names.</summary>
    private static Dictionary<string, string> Snapshot(string folder) =>
        Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
            .ToDictionary(
                path => Path.GetRelativePath(folder, path),
                File.ReadAllText,
                StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The download the install core is handed in a test: no network. Each call copies a prepared package to a fresh
    /// temporary file — the core deletes what it downloaded — and the calls are counted, so a test can tell a refusal
    /// that happened before the download from one that happened after it.
    /// </summary>
    private sealed class DownloadStub(string? package)
    {
        public List<string> Addresses { get; } = new();

        /// <summary>Runs before the package is handed over; a test uses it to wait for the caller's cancellation.</summary>
        public Func<CancellationToken, Task>? BeforeHandingOver { get; set; }

        public async Task<string> DownloadAsync(
            string url, long sizeBytes, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            Addresses.Add(url);
            if (BeforeHandingOver is not null) await BeforeHandingOver(cancellationToken).ConfigureAwait(true);
            var copy = Path.Combine(Path.GetTempPath(), "NitroLite-update-" + Guid.NewGuid().ToString("N") + ".zip");
            File.Copy(package!, copy);
            return copy;
        }
    }

    private static Task<UpdateInstallResult> InstallCoreAsync(
        UpdateCheckResult release, string install, DownloadStub download, bool isPackaged = true,
        CancellationToken cancellationToken = default) =>
        WindowsUpdateService.InstallCoreAsync(
            release, install, isPackaged, UpdateService.IsTrustedDownloadUrl, download.DownloadAsync, null,
            cancellationToken);

    [Fact]
    public async Task InstallCore_ADevelopmentBuild_IsRefusedBeforeAnythingIsDownloaded()
    {
        var install = InstallFolder();
        var before = Snapshot(install);
        var download = new DownloadStub(BuildZip("new exe"));

        var result = await InstallCoreAsync(Release("irrelevant"), install, download, isPackaged: false);

        Assert.False(result.Success);
        Assert.NotNull(result.Error);
        Assert.Empty(download.Addresses);
        Assert.Equal(before, Snapshot(install));
    }

    [Fact]
    public async Task InstallCore_AnAddressOutsideTheReleaseHosts_IsRefusedBeforeAnythingIsDownloaded()
    {
        var install = InstallFolder();
        var before = Snapshot(install);
        var download = new DownloadStub(BuildZip("new exe"));

        var result = await InstallCoreAsync(
            Release("irrelevant", "https://evil.example/NitroLite.zip"), install, download);

        Assert.False(result.Success);
        Assert.Empty(download.Addresses);
        Assert.Equal(before, Snapshot(install));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task InstallCore_AReleaseWithoutADigest_IsRefusedEvenWhenAPackageCanBeDownloaded(string? digest)
    {
        // The digest is the only thing standing between the user and a tampered package, so a release without one is
        // not installed however readily the package downloads.
        var install = InstallFolder();
        var before = Snapshot(install);
        var download = new DownloadStub(BuildZip("new exe"));

        var result = await InstallCoreAsync(Release(digest), install, download);

        Assert.False(result.Success);
        Assert.NotNull(result.Error);
        Assert.Empty(download.Addresses);
        Assert.Equal(before, Snapshot(install));
    }

    [Fact]
    public async Task InstallCore_APackageThatDoesNotMatchThePublishedDigest_IsNotInstalled()
    {
        var install = InstallFolder();
        var before = Snapshot(install);
        var download = new DownloadStub(BuildZip("tampered exe"));

        var result = await InstallCoreAsync(Release(DigestOf(BuildZip("genuine exe"))), install, download);

        Assert.False(result.Success);
        Assert.NotNull(result.Error);
        Assert.Equal(new[] { ReleaseZipUrl }, download.Addresses);
        Assert.Equal(before, Snapshot(install));
    }

    [Fact]
    public async Task InstallCore_ThePackageMatchingThePublishedDigest_IsInstalledIntoTheGivenFolder()
    {
        var install = InstallFolder();
        var package = BuildZip("new exe");

        var result = await InstallCoreAsync(Release(DigestOf(package)), install, new DownloadStub(package));

        Assert.True(result.Success, result.Error);
        Assert.Equal(Path.Combine(install, "NitroLite.exe"), result.ExecutablePath);
        Assert.Equal("new exe", File.ReadAllText(Path.Combine(install, "NitroLite.exe")));
        Assert.Equal("MIT", File.ReadAllText(Path.Combine(install, "LICENSE")));
        Assert.Empty(Directory.GetFiles(install, "*.new"));
    }

    [Fact]
    public async Task InstallCore_WhenTheCallerCancels_ReportsTheCancellationAndLeavesTheFolderAsItWas()
    {
        // A cancelled download used to come back as "could not be installed: The operation was canceled", which the
        // card printed as a failure and the log recorded as a warning. It is neither: the user asked for it.
        var install = InstallFolder();
        var before = Snapshot(install);
        var download = new DownloadStub(BuildZip("new exe"))
        {
            BeforeHandingOver = async token => await Task.Delay(Timeout.InfiniteTimeSpan, token).ConfigureAwait(false)
        };
        using var cancellation = new CancellationTokenSource();

        var installing = InstallCoreAsync(Release("irrelevant"), install, download, cancellationToken: cancellation.Token);
        await Phase3Fakes.WaitUntilAsync(() => download.Addresses.Count == 1);
        cancellation.Cancel();

        var result = await installing.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(result.Cancelled);
        Assert.False(result.Success);
        Assert.Null(result.ExecutablePath);
        Assert.Equal(before, Snapshot(install));
    }
    // ---- SEC-39: the Linux install answers a cancellation the same way -----------------------------------

    /// <summary>A Linux command runner that finds pkexec and records every command it is asked to run.</summary>
    private sealed class PkexecRunner : NitroLite.Linux.ICommandRunner
    {
        public List<string> Commands { get; } = new();

        public string? Find(string name) => name == "pkexec" ? "/usr/bin/pkexec" : null;

        public NitroLite.Linux.CommandResult Run(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout)
        {
            Commands.Add(fileName);
            return new NitroLite.Linux.CommandResult(0, "", "");
        }
    }

    [Fact]
    public async Task LinuxInstall_WhenTheCallerCancels_ReportsTheCancellationAndRunsNothing()
    {
        // The Linux install let the cancellation escape — its contract says it never throws — so the card printed
        // "could not be installed: The operation was canceled" for something the user had asked for.
        var runner = new PkexecRunner();
        var service = new NitroLite.Linux.LinuxUpdateService(
            new NitroLite.Linux.Sysfs.InMemorySysfsFileSystem(), runner, NitroLite.Linux.LinuxInstallKind.Deb,
            download: async (_, _, _, token) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token).ConfigureAwait(false);
                return "unreachable";
            });
        using var cancellation = new CancellationTokenSource();
        var release = new UpdateCheckResult("v9.9.9", null, new string('a', 64),
            "https://github.com/canerztk8/NitroLite/releases/download/v9.9.9/NitroLite-v9.9.9-amd64.deb",
            "NitroLite-v9.9.9-amd64.deb", 200);

        var installing = service.InstallAsync(release, null, cancellation.Token);
        cancellation.Cancel();

        var result = await installing.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(result.Cancelled);
        Assert.False(result.Success);
        Assert.Empty(runner.Commands);
    }

    // ---- TEST-18: the host check at every redirect -------------------------------------------------------

    private static bool LoopbackOnly(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var address) && address.Host == "127.0.0.1";

    [Fact]
    public async Task DownloadAsync_ARedirectToAHostThatIsNotTrusted_IsRefusedBeforeItIsContacted()
    {
        // The download follows redirects by hand so that the host can be checked again at every hop. No test reached
        // that check: the test server only ever answered 200, and the host check was replaced with "always true", so
        // neither the redirect branch nor the check inside it ever ran.
        const string otherHost = "http://127.0.0.2/NitroLite-v1.2.0-win-x64.zip";
        var payload = Encoding.ASCII.GetBytes("a package that was redirected");
        using var server = new UpdateServiceTests.TinyHttpServer(payload, redirectLocation: otherHost);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            UpdateService.DownloadAsync(server.Url, payload.Length, null, LoopbackOnly, CancellationToken.None));

        Assert.Contains(otherHost, refusal.Message);
        // The first address was asked; the one it redirected to was not.
        Assert.Equal(1, server.Requests);
        Assert.Empty(LeftBehind(payload));
    }

    [Fact]
    public async Task DownloadAsync_ARedirectThatStaysOnTheTrustedHost_IsFollowed()
    {
        // A relative Location resolves against the address that was just checked, so it stays on the trusted host;
        // the package behind it is the one that is downloaded.
        var payload = Encoding.ASCII.GetBytes("a package behind a redirect");
        using var server = new UpdateServiceTests.TinyHttpServer(
            payload, redirectLocation: "/redirected/NitroLite-v1.2.0-win-x64.zip");

        var file = await UpdateService.DownloadAsync(server.Url, payload.Length, null, LoopbackOnly, CancellationToken.None);
        try
        {
            Assert.Equal(payload, File.ReadAllBytes(file));
            Assert.Equal(2, server.Requests);
        }
        finally
        {
            UpdateService.CleanUp(file);
        }
    }

    // ---- LEAK-11 / LEAK-12: objects and buffers that were not released ----------------------------------

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NitroLite.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    [Fact]
    public void SetBrightness_DisposesTheObjectTheWmiCallReturns()
    {
        // The call cannot run in a test — it changes the brightness of the real panel — so the guard reads the source:
        // the object InvokeMethod returns is a COM wrapper, and it is released the same way as the one it was given.
        var source = File.ReadAllText(
            Path.Combine(RepoRoot(), "NitroLite.Windows", "Core", "ScreenBrightnessService.cs"));

        Assert.Contains("using var inParams = row.GetMethodParameters(\"WmiSetBrightness\");", source);
        Assert.Contains("using var outParams = row.InvokeMethod(\"WmiSetBrightness\", inParams, null);", source);
    }

    /// <summary>
    /// An array pool that hands out a new array for every rent and remembers each one, so a test can tell whether a
    /// buffer that was rented came back.
    /// </summary>
    private sealed class TrackingPool : ArrayPool<byte>
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<byte[]> _rented = new();
        private readonly System.Collections.Concurrent.ConcurrentQueue<byte[]> _returned = new();

        public override byte[] Rent(int minimumLength)
        {
            var array = new byte[minimumLength];
            _rented.Enqueue(array);
            return array;
        }

        public override void Return(byte[] array, bool clearArray = false)
        {
            Assert.Contains(array, _rented);
            Assert.DoesNotContain(array, _returned);
            _returned.Enqueue(array);
        }

        /// <summary>How many rented buffers have not come back.</summary>
        public int Outstanding => _rented.Count - _returned.Count;
    }

    /// <summary>
    /// A stream that answers the frame header and then holds the body read: until it is cancelled, or by throwing
    /// <see cref="ObjectDisposedException"/> when <c>disposeOnRead</c> is set, as a stream disposed under a pending
    /// read does.
    /// </summary>
    private sealed class StalledBodyStream(bool disposeOnRead) : Stream
    {
        /// <summary>The frame header: a payload length of 4096 bytes, as a little-endian int32.</summary>
        private readonly byte[] _header = { 0, 16, 0, 0 };
        private int _served;

        public bool BodyRequested => Volatile.Read(ref _served) >= _header.Length;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_served < _header.Length)
            {
                var count = Math.Min(buffer.Length, _header.Length - _served);
                _header.AsMemory(_served, count).CopyTo(buffer);
                _served += count;
                return count;
            }

            ObjectDisposedException.ThrowIf(disposeOnRead, this);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            return 0;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task ReadFrameAsync_WhenTheReadIsCancelled_ReturnsThePayloadBufferToThePool()
    {
        // A command timeout cancels the client's read and the server's read is cancelled when its parent goes away.
        // The payload buffer of the frame that was being read was left to the garbage collector on both paths.
        var pool = new TrackingPool();
        using var cancellation = new CancellationTokenSource();
        using var stream = new StalledBodyStream(disposeOnRead: false);

        var reading = WmiWorkerProtocol.ReadFrameAsync(stream, pool, cancellation.Token);
        await Phase3Fakes.WaitUntilAsync(() => stream.BodyRequested);
        Assert.Equal(1, pool.Outstanding);

        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);

        Assert.Equal(0, pool.Outstanding);
    }

    [Fact]
    public async Task ReadFrameAsync_WhenTheStreamIsDisposedUnderTheRead_ReturnsThePayloadBufferToThePool()
    {
        var pool = new TrackingPool();
        using var stream = new StalledBodyStream(disposeOnRead: true);

        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            WmiWorkerProtocol.ReadFrameAsync(stream, pool, CancellationToken.None));

        Assert.Equal(0, pool.Outstanding);
    }

    [Fact]
    public async Task ReadFrameAsync_WhenTheFrameEndsEarly_ReturnsThePayloadBufferToThePool()
    {
        // The path that already returned the buffer: it must keep doing so after the change.
        var pool = new TrackingPool();
        using var truncated = new MemoryStream(new byte[] { 0, 16, 0, 0, 1, 2, 3 });

        var frame = await WmiWorkerProtocol.ReadFrameAsync(truncated, pool, CancellationToken.None);

        Assert.Null(frame);
        Assert.Equal(0, pool.Outstanding);
    }

    [Fact]
    public async Task ReadFrameAsync_AWholeFrame_HandsItsBufferToTheCallerAndReturnsOnlyTheHeader()
    {
        // The buffer of a frame that was read belongs to the caller until it returns it; the reader must not return
        // it as well, or the caller would be reading an array another renter already has.
        var pool = new TrackingPool();
        using var stream = new MemoryStream(new byte[] { 3, 0, 0, 0, 7, 8, 9 });

        var frame = await WmiWorkerProtocol.ReadFrameAsync(stream, pool, CancellationToken.None);

        Assert.NotNull(frame);
        Assert.Equal(3, frame!.Value.Length);
        Assert.Equal(new byte[] { 7, 8, 9 }, frame.Value.Buffer.AsSpan(0, 3).ToArray());
        Assert.Equal(1, pool.Outstanding);

        pool.Return(frame.Value.Buffer);
        Assert.Equal(0, pool.Outstanding);
    }

    // ---- LEAK-07: the root helper client has an owner --------------------------------------------------

    [Fact]
    public void AppHost_Dispose_ClosesTheRootHelperClientItWasGiven()
    {
        // The client opens its connection on the first write, and nothing in the owner chain ever closed it: the
        // socket lived until the process ended, and the helper saw an abrupt disconnect instead of a clean one.
        var client = new NitroLite.Linux.LinuxHelperClient(TempPath("helper.sock"));
        Assert.False(client.IsDisposed);

        var host = NitroLite.Desktop.AppHost.Create(ServicesWith(client));
        host.Dispose();

        Assert.True(client.IsDisposed, "AppHost.Dispose left the helper client open.");
    }

    /// <summary>Services with nothing but a settings file and the one thing the test is about.</summary>
    private static NitroLite.Desktop.PlatformServices ServicesWith(IDisposable? linuxHelper) =>
        new(
            new AppSettings(),          // Settings
            TempPath("settings.json"),  // SettingsPath
            null,                       // Hardware
            null,                       // Platform
            null,                       // Rescan
            null,                       // AutoStart
            null,                       // GameProfiles
            null,                       // SchoolMode
            null,                       // RefreshRate
            null,                       // PowerState
            null,                       // CpuBoost
            null,                       // GameLibrary
            null,                       // MouseProfiles
            null,                       // Monitor
            null,                       // MemoryCleaner
            null,                       // OpenRgb
            null,                       // BatteryHealth
            null,                       // StorageHealth
            null,                       // Debloat
            null,                       // SystemTools
            null,                       // Updates
            null,                       // Diagnostics
            null,                       // DirectWmi
            null,                       // RunAtStartup
            null,                       // NitroKey
            null,                       // NitroSense
            null,                       // SettingsLoad
            Task.CompletedTask,         // ProbeTask
            linuxHelper);               // LinuxHelper

    // ---- SEC-06: the diagnostic report follows the update switch, and is logged ------------------------

    /// <summary>An HTTP handler that answers the way the endpoint does and counts the reports it was given.</summary>
    private sealed class AcceptingHandler : HttpMessageHandler
    {
        private int _reports;

        public int Reports => Volatile.Read(ref _reports);

        /// <summary>Completes when the first report arrives, so a test can give a wrongly sent one time to show up.</summary>
        public TaskCompletionSource First { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _reports);
            First.TrySetResult();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted));
        }
    }

    private static HardwareDiagnosticReport DiagnosticReport() => new()
    {
        Model = "AN16-61",
        Board = "EV9_SKF",
        BiosVersion = "1.53",
        FailedControl = HardwareDiagnosticClient.KeyboardLightingControl,
        AttemptedTransport = HardwareDiagnosticClient.HidTransport,
        AvailableWmiMethods = new[] { "SetGamingMiscSetting" },
        TimestampUtc = DateTimeOffset.UnixEpoch
    };

    [Fact]
    public async Task DiagnosticReport_WhileTheSwitchIsOff_IsNotSent()
    {
        // The report was tied to no switch at all: it went out on a machine that had never been told about it, while
        // the README promised there was no telemetry.
        var handler = new AcceptingHandler();
        using var http = new HttpClient(handler);
        var client = new HardwareDiagnosticClient(
            identity: () => new HardwareDiagnosticIdentity(),
            http: http,
            endpoint: new Uri("https://diagnostics.invalid/report"),
            enabled: () => false);

        // Both ways a report leaves: the background path a failure takes, and the awaited one.
        client.ReadBackMismatch(HardwareDiagnosticClient.KeyboardLightingControl);
        await client.SendAsync(DiagnosticReport());

        // A report queued in the background would reach the handler well inside this wait.
        await Task.WhenAny(handler.First.Task, Task.Delay(500));
        Assert.Equal(0, handler.Reports);
    }

    [Fact]
    public async Task DiagnosticReport_AFailureWhileTheSwitchIsOff_IsNotHeldBackForAfterItIsTurnedOn()
    {
        // Nothing that happened while off is sent later, behind the user's back; and the first failure after the
        // switch is turned on is reported, because the one from before was not spent as "already remembered".
        var on = false;
        var handler = new AcceptingHandler();
        using var http = new HttpClient(handler);
        var client = new HardwareDiagnosticClient(
            identity: () => new HardwareDiagnosticIdentity(),
            http: http,
            endpoint: new Uri("https://diagnostics.invalid/report"),
            enabled: () => on);

        client.ReadBackMismatch(HardwareDiagnosticClient.KeyboardLightingControl);
        await Task.WhenAny(handler.First.Task, Task.Delay(500));
        Assert.Equal(0, handler.Reports);

        on = true;
        client.ReadBackMismatch(HardwareDiagnosticClient.KeyboardLightingControl);

        await Phase3Fakes.WaitUntilAsync(() => handler.Reports == 1);
        Assert.Equal(1, handler.Reports);
    }

    [Fact]
    public async Task DiagnosticReport_ASendIsALineInTheLogThatNamesTheEndpoint()
    {
        // The send was deliberately silent. A report that leaves the machine is something the log has to say.
        var endpoint = new Uri($"https://diagnostics.invalid/{Guid.NewGuid():N}/report");
        var handler = new AcceptingHandler();
        using var http = new HttpClient(handler);
        var client = new HardwareDiagnosticClient(http: http, endpoint: endpoint, enabled: () => true);

        await client.SendAsync(DiagnosticReport());
        AppLog.Flush();

        Assert.Equal(1, handler.Reports);
        Assert.Contains(endpoint.ToString(), AppLog.ReadAllText());
    }

    [Fact]
    public void AppHost_TiesTheDiagnosticReportToTheUpdateSwitch()
    {
        // The composition root is the one place that builds the client for the app, so the switch it is given is
        // read from the source: the update check's switch, read live, not a copy taken at start-up.
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "NitroLite.Desktop", "AppHost.cs"));

        Assert.Contains("enabled: () => settings.AutoUpdateCheck", source);
    }

    // ---- SEC-41: the helper's systemd unit ------------------------------------------------------------

    [Fact]
    public void HelperUnit_TakesAwayWhatTheRootHelperDoesNotNeed()
    {
        // The unit said "everything else the helper does not need is taken away" and left /dev, the kernel log and the
        // rest of /proc open to a process running as root. These are the options known to be safe for the .NET helper.
        var unit = File.ReadAllText(Path.Combine(RepoRoot(), "packaging", "linux", "nitrolite-helper.service.in"));

        foreach (var option in new[]
                 {
                     "PrivateDevices=yes",          // the helper writes sysfs attributes and never a /dev file
                     "ProtectKernelLogs=yes",
                     "ProcSubset=pid",              // the /proc/<pid> entries it reads to recognise a caller stay
                     "SystemCallFilter=@system-service",
                     "UMask=0077"                   // what the helper creates is root's alone
                 })
        {
            Assert.Contains("\n" + option + "\n", unit);
        }

        // The three that would break it are set nowhere in the file, only named in the comment that says why.
        foreach (var option in new[]
                 {
                     "MemoryDenyWriteExecute=",    // the JIT needs writable, executable memory
                     "ProtectProc=",               // invisible would hide the caller's own /proc entry
                     "ProtectKernelTunables="      // would make the sysfs writes read-only
                 })
        {
            Assert.DoesNotContain("\n" + option, unit);
        }

        // The unit file is read by systemd on Linux: a carriage return at the end of a line becomes part of the value.
        Assert.DoesNotContain("\r", unit);
    }


    // ---- SEC-40: the helper's places are not one local user's to take --------------------------------------

    /// <summary>What a refused connection is answered, as the helper writes it.</summary>
    private const string Refusal = "{\"ok\":false,\"error\":\"not-authorized\"}";

    private const string ListRequest = "{\"op\":\"list\"}";

    private static (Socket Listener, string Path) HelperListen()
    {
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        var path = Path.Combine(Path.GetTempPath(), $"nl-sec40-{Guid.NewGuid():N}.sock");
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen(64);
        return (listener, path);
    }

    /// <summary>The machine the helper serves: one setting it may write, so a list answer is not empty.</summary>
    private static NitroLite.Linux.Sysfs.InMemorySysfsFileSystem HelperMachine()
    {
        var fs = new NitroLite.Linux.Sysfs.InMemorySysfsFileSystem();
        fs.WithFile("/sys/class/dmi/id/sys_vendor", "Acer\n");
        fs.WithFile("/sys/class/dmi/id/product_name", "Nitro AN16-41\n");
        fs.WithFile("/sys/class/dmi/id/board_name", "Sierra_PEH\n");
        fs.WithFile("/proc/sys/kernel/osrelease", "7.4.0-1-generic\n");
        fs.WithDirectory(NitroLite.Linux.LinuxPaths.AcerWmiModule);
        fs.WithFile(NitroLite.Linux.LinuxPaths.PlatformProfile, "balanced\n");
        fs.WithFile(NitroLite.Linux.LinuxPaths.PlatformProfileChoices, "low-power quiet balanced balanced-performance performance\n");
        return fs;
    }

    private static NitroLite.Linux.LinuxHelperPolicy HelperPolicy(NitroLite.Linux.Sysfs.InMemorySysfsFileSystem fs) =>
        NitroLite.Linux.LinuxHelperPolicy.For(
            new NitroLite.Linux.LinuxCapabilityProbe(fs, ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null, out _)).Probe(),
            fs);

    /// <summary>
    /// Stands in for the kernel's SO_PEERCRED and for polkit. The uid reader labels each accepted connection with
    /// whatever <see cref="NextUid"/> holds when the server accepts it (the server reads it on accept, in connect
    /// order); the authorizer then says yes to the one uid that stands for the app and no to every other, the way
    /// polkit says yes to the user at the active session and to nobody else. <see cref="HoldStrangers"/> keeps a
    /// refusal waiting for <see cref="Release"/>, the way a slow pkcheck does.
    /// </summary>
    private sealed class Callers : NitroLite.Linux.ICallerAuthorizer
    {
        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Socket, Label> _uids = new();
        private readonly int _app;
        private int _nextUid;
        private int _labelled;
        private int _asked;

        public Callers(int app) => _app = app;

        /// <summary>The uid the next accepted connection is labelled with; set it before connecting.</summary>
        public int NextUid
        {
            get => Volatile.Read(ref _nextUid);
            set => Volatile.Write(ref _nextUid, value);
        }

        /// <summary>How many connections have been labelled so far.</summary>
        public int Labelled => Volatile.Read(ref _labelled);

        /// <summary>How many connections the authorizer has been asked about.</summary>
        public int Asked => Volatile.Read(ref _asked);

        /// <summary>Makes every refusal of a stranger wait for <see cref="Release"/>.</summary>
        public bool HoldStrangers { get; set; }

        public ManualResetEventSlim Release { get; } = new(false);

        public int? UidOf(Socket accepted)
        {
            var uid = NextUid;
            _uids.Add(accepted, new Label { Uid = uid });
            Interlocked.Increment(ref _labelled);
            return uid;
        }

        public bool IsAuthorized(Socket client)
        {
            Interlocked.Increment(ref _asked);
            var app = _uids.TryGetValue(client, out var label) && label.Uid == _app;
            if (!app && HoldStrangers) Release.Wait(TimeSpan.FromSeconds(30));
            return app;
        }
    }

    /// <summary>The uid a connection was labelled with; a class so the table can hold it.</summary>
    private sealed class Label
    {
        public int Uid;
    }

    private static Socket Stranger(string socketPath)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Connect(new UnixDomainSocketEndPoint(socketPath));
        return socket;
    }

    /// <summary>Sends one line and reads the one line back; null when the helper closed the connection without an answer.</summary>
    private static async Task<string?> ExchangeAsync(Socket socket, string line)
    {
        var stream = new NetworkStream(socket, ownsSocket: false);
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        await stream.WriteAsync(bytes).ConfigureAwait(false);

        var buffer = new byte[512];
        socket.ReceiveTimeout = 5000;
        var read = await stream.ReadAsync(buffer).ConfigureAwait(false);
        return read == 0 ? null : Encoding.UTF8.GetString(buffer, 0, read).TrimEnd();
    }

    [Fact]
    public async Task Helper_AFloodFromOneUser_LeavesTheRealClientItsPlace()
    {
        // The socket is world-connectable, and every connection used to hold one of the eight places until polkit had
        // refused it. A few dozen connections from one other user, opened and never read, kept all eight busy for as
        // long as the user cared to repeat it, and the app's own connection was closed at the door. One caller now
        // holds at most two places while it is unverified, so the app is let in while the flood is on. The flood's
        // authorization never answers here: the worst case, and the one a slow pkcheck produces for real.
        var (listener, socketPath) = HelperListen();
        using var _ = listener;
        var fs = HelperMachine();
        var callers = new Callers(app: 1000) { HoldStrangers = true };
        using var server = new NitroLite.Linux.LinuxHelperServer(listener, HelperPolicy(fs), fs, callers, peerUid: callers.UidOf);
        using var stop = new CancellationTokenSource();
        var serving = server.RunAsync(stop.Token);
        var flood = new List<Socket>();
        try
        {
            callers.NextUid = 2000;
            for (var i = 0; i < 3 * NitroLite.Linux.LinuxHelperServer.MaxConnections; i++) flood.Add(Stranger(socketPath));
            await Phase3Fakes.WaitUntilAsync(() => callers.Labelled == flood.Count, 10000); // the whole flood is the stranger's
            await Phase3Fakes.WaitUntilAsync(() => callers.Asked == NitroLite.Linux.LinuxHelperServer.MaxUnverifiedPerCaller, 10000);

            callers.NextUid = 1000;
            using var app = new NitroLite.Linux.LinuxHelperClient(socketPath);
            Assert.NotEmpty(app.Allowed);
            Assert.Equal(NitroLite.Linux.HelperState.Ready, app.State);

            // Polkit was asked about the flood exactly as often as one caller has waiting places (the third ask is
            // the app's own): the rest of the flood was closed before any authorization work.
            Assert.Equal(NitroLite.Linux.LinuxHelperServer.MaxUnverifiedPerCaller + 1, callers.Asked);
        }
        finally
        {
            callers.Release.Set();
            foreach (var socket in flood) socket.Dispose();
            await stop.CancelAsync();
            await serving;
            File.Delete(socketPath);
        }
    }

    [Fact]
    public async Task Helper_ACallerMayHoldTwoPlacesWhileUnverified_TheThirdIsClosedWithoutAskingPolkit()
    {
        var (listener, socketPath) = HelperListen();
        using var _ = listener;
        var fs = HelperMachine();
        var callers = new Callers(app: 1000) { HoldStrangers = true };
        using var server = new NitroLite.Linux.LinuxHelperServer(listener, HelperPolicy(fs), fs, callers, peerUid: callers.UidOf);
        using var stop = new CancellationTokenSource();
        var serving = server.RunAsync(stop.Token);
        var waiting = new List<Socket>();
        try
        {
            callers.NextUid = 2000;
            waiting.Add(Stranger(socketPath));
            waiting.Add(Stranger(socketPath));
            waiting.Add(Stranger(socketPath));

            // The third is closed at once: no answer, just the end of the connection.
            waiting[2].ReceiveTimeout = 5000;
            Assert.Equal(0, waiting[2].Receive(new byte[16]));

            // The first two are inside the authorization they are waiting for; the third never got one.
            await Phase3Fakes.WaitUntilAsync(() => callers.Asked == 2, 10000);
            await Task.Delay(300);
            Assert.Equal(2, callers.Asked);

            // The app is a different caller and is not made to wait behind them.
            callers.NextUid = 1000;
            using var app = new NitroLite.Linux.LinuxHelperClient(socketPath);
            Assert.NotEmpty(app.Allowed);

            // Let the two refusals finish: each one's request, sent while it waited, gets its answer in full.
            var first = ExchangeAsync(waiting[0], ListRequest);
            var second = ExchangeAsync(waiting[1], ListRequest);
            callers.Release.Set();
            Assert.Equal(Refusal, await first);
            Assert.Equal(Refusal, await second);
        }
        finally
        {
            callers.Release.Set();
            foreach (var socket in waiting) socket.Dispose();
            await stop.CancelAsync();
            await serving;
            File.Delete(socketPath);
        }
    }

    [Fact]
    public async Task Helper_AUserRefusedThreeTimesInTenSeconds_IsNotAskedToPolkitAgainUntilTheWindowPasses()
    {
        var (listener, socketPath) = HelperListen();
        using var _ = listener;
        var fs = HelperMachine();
        var callers = new Callers(app: 1000);
        long now = 10_000;
        using var server = new NitroLite.Linux.LinuxHelperServer(listener, HelperPolicy(fs), fs, callers,
            peerUid: callers.UidOf, clock: () => Interlocked.Read(ref now));
        using var stop = new CancellationTokenSource();
        var serving = server.RunAsync(stop.Token);
        try
        {
            callers.NextUid = 2000;
            for (var i = 0; i < NitroLite.Linux.LinuxHelperServer.MaxRefusalsPerCallerPerWindow; i++)
            {
                var stranger = Stranger(socketPath);
                using (stranger) Assert.Equal(Refusal, await ExchangeAsync(stranger, ListRequest));
                await Phase3Fakes.WaitUntilAsync(() => server.ActiveConnections == 0, 5000); // its place is given back
            }

            Assert.Equal(NitroLite.Linux.LinuxHelperServer.MaxRefusalsPerCallerPerWindow, callers.Asked);

            // Still inside the window: answered, and polkit is not asked about this caller again.
            var again = Stranger(socketPath);
            using (again) Assert.Equal(Refusal, await ExchangeAsync(again, ListRequest));
            await Phase3Fakes.WaitUntilAsync(() => server.ActiveConnections == 0, 5000);
            Assert.Equal(NitroLite.Linux.LinuxHelperServer.MaxRefusalsPerCallerPerWindow, callers.Asked);

            // The window has passed: asked again.
            Interlocked.Add(ref now, (long)NitroLite.Linux.LinuxHelperServer.RefusalWindow.TotalMilliseconds + 1);
            var later = Stranger(socketPath);
            using (later) Assert.Equal(Refusal, await ExchangeAsync(later, ListRequest));
            await Phase3Fakes.WaitUntilAsync(() => server.ActiveConnections == 0, 5000);
            Assert.Equal(NitroLite.Linux.LinuxHelperServer.MaxRefusalsPerCallerPerWindow + 1, callers.Asked);

            // Another user's refusals are not this one's: the app is asked about and let in.
            callers.NextUid = 1000;
            using var app = new NitroLite.Linux.LinuxHelperClient(socketPath);
            Assert.NotEmpty(app.Allowed);
        }
        finally
        {
            await stop.CancelAsync();
            await serving;
            File.Delete(socketPath);
        }
    }

    [Fact]
    public async Task Helper_ARefusedConnectionThatSentNothing_IsLetGoAtOnce_AndStillHasTheWholeAnswer()
    {
        // The second of waiting after a refusal exists for a peer that has request bytes in the socket nobody read:
        // closing over those is what turns the close into a reset on the peer's side. A connection that sent nothing
        // has no such bytes, and used to hold its place for the full second anyway.
        var (listener, socketPath) = HelperListen();
        using var _ = listener;
        var fs = HelperMachine();
        var callers = new Callers(app: 1000);
        using var server = new NitroLite.Linux.LinuxHelperServer(listener, HelperPolicy(fs), fs, callers, peerUid: callers.UidOf);
        using var stop = new CancellationTokenSource();
        var serving = server.RunAsync(stop.Token);
        try
        {
            callers.NextUid = 2000;
            using var silent = Stranger(socketPath);

            // The connection has to be accepted before it can be let go: waiting for zero while the accept loop has not
            // run yet would pass without measuring anything. Then the wait itself is measured — a peer that sent
            // nothing must be let go well inside the one-second linger the old code applied to it as well.
            await Phase3Fakes.WaitUntilAsync(() => server.ActiveConnections == 1, 3000);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            await Phase3Fakes.WaitUntilAsync(() => server.ActiveConnections == 0, 3000);
            watch.Stop();
            Assert.True(watch.Elapsed < TimeSpan.FromMilliseconds(900), $"the silent peer held its place for {watch.ElapsedMilliseconds} ms");

            // Nothing was lost by not waiting: the answer is in the peer's socket, then the end of the connection.
            silent.ReceiveTimeout = 5000;
            var buffer = new byte[256];
            var read = silent.Receive(buffer, SocketFlags.None);
            Assert.Equal(Refusal + "\n", Encoding.UTF8.GetString(buffer, 0, read));
            Assert.Equal(0, silent.Receive(buffer, SocketFlags.None));
        }
        finally
        {
            await stop.CancelAsync();
            await serving;
            File.Delete(socketPath);
        }
    }

    [Fact]
    public void CallerAdmission_LetsACallerHoldTwoUnverifiedPlaces_AndNoMore_UntilOneLeaves()
    {
        var admission = new NitroLite.Linux.CallerAdmission(2, 3, TimeSpan.FromSeconds(10), () => 0);

        Assert.True(admission.TryEnterUnverified(2000));
        Assert.True(admission.TryEnterUnverified(2000));
        Assert.False(admission.TryEnterUnverified(2000), "the third unverified connection of one caller was given a place");

        admission.LeftUnverified(2000);
        Assert.True(admission.TryEnterUnverified(2000));
    }

    [Fact]
    public void CallerAdmission_OneCallersPlacesAreNotAnotherCallers_AndUnreadableCredentialsAreOneCaller()
    {
        var admission = new NitroLite.Linux.CallerAdmission(2, 3, TimeSpan.FromSeconds(10), () => 0);

        Assert.True(admission.TryEnterUnverified(2000));
        Assert.True(admission.TryEnterUnverified(2000));
        Assert.False(admission.TryEnterUnverified(2000));

        Assert.True(admission.TryEnterUnverified(1000)); // the app is not turned away for the stranger's connections
        Assert.True(admission.TryEnterUnverified(1000));
        Assert.False(admission.TryEnterUnverified(1000));

        Assert.True(admission.TryEnterUnverified(NitroLite.Linux.CallerAdmission.UnknownCaller));
        Assert.True(admission.TryEnterUnverified(NitroLite.Linux.CallerAdmission.UnknownCaller));
        Assert.False(admission.TryEnterUnverified(NitroLite.Linux.CallerAdmission.UnknownCaller));
    }

    [Fact]
    public void CallerAdmission_OncePolkitSaysYes_ThePlaceIsGivenBackAndTheRefusalsAreForgotten()
    {
        long now = 0;
        var admission = new NitroLite.Linux.CallerAdmission(2, 3, TimeSpan.FromSeconds(10), () => Interlocked.Read(ref now));

        Assert.True(admission.TryEnterUnverified(1000));
        Assert.True(admission.TryEnterUnverified(1000));
        Assert.False(admission.TryEnterUnverified(1000));

        admission.Authorized(1000); // a verified connection is not one of the waiting ones
        Assert.True(admission.TryEnterUnverified(1000));

        admission.Refused(1000);
        admission.Refused(1000);
        admission.Refused(1000);
        Assert.True(admission.IsOverBudget(1000));

        admission.Authorized(1000); // the session became active and polkit said yes
        Assert.False(admission.IsOverBudget(1000));
    }

    [Fact]
    public void CallerAdmission_RefusalsAreCountedPerCallerAndPerWindow()
    {
        long now = 0;
        var admission = new NitroLite.Linux.CallerAdmission(2, 3, TimeSpan.FromSeconds(10), () => Interlocked.Read(ref now));

        Assert.False(admission.Refused(2000));
        Assert.False(admission.Refused(2000));
        Assert.False(admission.IsOverBudget(2000));
        Assert.True(admission.Refused(2000), "the refusal that uses up the budget was not announced");
        Assert.True(admission.IsOverBudget(2000));
        Assert.False(admission.Refused(2000)); // announced once, not on every refusal after it
        Assert.False(admission.IsOverBudget(1000), "one caller's refusals were held against another");

        Interlocked.Add(ref now, 9999);
        Assert.True(admission.IsOverBudget(2000));
        Interlocked.Add(ref now, 2);
        Assert.False(admission.IsOverBudget(2000)); // the window has passed

        Assert.False(admission.Refused(2000)); // a new window starts from zero
        Assert.False(admission.IsOverBudget(2000));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(4096, true)]
    public void NeedsDrain_OnlyWhenThePeerLeftRequestBytesBehind(int unreadRequestBytes, bool expected) =>
        Assert.Equal(expected, NitroLite.Linux.LinuxHelperServer.NeedsDrain(unreadRequestBytes));

}
