using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Wmi;
using NitroLite.Desktop.ViewModels;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The startup refresh of the published profile table: an unchanged table costs one conditional request and nothing
/// else — no file written, no hardware rescan. Everything runs against a server on the loopback address.
/// </summary>
public sealed class RemoteProfileRefreshTests : IDisposable
{
    private const string ETag = "W/\"v1\"";

    private static readonly string Table = TableWith(6200);
    private static readonly string NewTable = TableWith(6300);

    private readonly string _dir;
    private readonly Server _server = new();
    private readonly HttpClient _client;

    public RemoteProfileRefreshTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "NitroLite-remoteprofiles-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _client = new HttpClient(new ToLoopback(_server.Port, RemoteProfiles.CreateHandler()));
    }

    public void Dispose()
    {
        _client.Dispose();
        _server.Dispose();
        TestDataIsolation.DeleteFolder(_dir);
    }

    private string Cache => Path.Combine(_dir, "profiles.remote.json");
    private string Stamp => ProfileCatalog.RemoteStampPathFor(Cache);
    private string Validator => Cache + ".etag";

    private static string TableWith(int rpm) =>
        "{ \"schemaVersion\": 1, \"profiles\": [ { \"id\": \"remote-an16-61\", " +
        "\"match\": { \"modelCodes\": [ \"AN16-61\" ] }, \"maxFanRpm\": { \"cpu\": " + rpm + ", \"gpu\": 6000 } } ] }";

    private Task<RemoteProfileResult> Refresh(TimeSpan? timeout = null) =>
        RemoteProfiles.RefreshAsync(_client, Cache, timeout ?? TimeSpan.FromSeconds(10), CancellationToken.None);

    /// <summary>One good fetch, then every file is back-dated so a later write cannot hide.</summary>
    private async Task Seed()
    {
        _server.Reply = _ => Server.Ok(Table, ETag);
        Assert.True((await Refresh()).Saved);
        _server.Requests.Clear();
        foreach (var file in Directory.GetFiles(_dir)) File.SetLastWriteTimeUtc(file, Old);
    }

    private static readonly DateTime Old = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private void AssertNothingWritten() =>
        Assert.All(Directory.GetFiles(_dir), file => Assert.Equal(Old, File.GetLastWriteTimeUtc(file)));

    [Fact]
    public async Task TheFirstFetch_AsksForACompressedBody_AndNoValidator()
    {
        _server.Reply = _ => Server.Ok(Table, ETag, gzip: true);

        var result = await Refresh();

        Assert.True(result.Saved);
        Assert.Equal(Table, File.ReadAllText(Cache));
        var request = Assert.Single(_server.Requests);
        Assert.Contains("Accept-Encoding: gzip", request, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("If-None-Match", request, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NotModified_WritesNothing_AndAsksForNoRescan()
    {
        await Seed();
        _server.Reply = request => request.Contains("If-None-Match: " + ETag) ? Server.NotModified() : Server.Ok(Table, ETag);

        var result = await Refresh();

        Assert.False(result.Saved);
        Assert.True(result.Unchanged);
        Assert.Contains("If-None-Match: " + ETag, Assert.Single(_server.Requests));
        AssertNothingWritten();
    }

    [Fact]
    public async Task TheSameBytesResent_WriteNothing_AndAskForNoRescan()
    {
        await Seed();
        _server.Reply = _ => Server.Ok(Table, ETag, gzip: true);

        var result = await Refresh();

        Assert.False(result.Saved);
        Assert.True(result.Unchanged);
        AssertNothingWritten();
    }

    [Fact]
    public async Task AChangedTable_IsInstalled_AndItsValidatorIsSentNextTime()
    {
        await Seed();
        _server.Reply = _ => Server.Ok(NewTable, "\"v2\"", gzip: true);

        Assert.True((await Refresh()).Saved);
        Assert.Equal(NewTable, File.ReadAllText(Cache));

        _server.Requests.Clear();
        _server.Reply = _ => Server.NotModified();
        Assert.True((await Refresh()).Unchanged);
        Assert.Contains("If-None-Match: \"v2\"", Assert.Single(_server.Requests));
    }

    [Theory]
    [InlineData("cache missing")]
    [InlineData("cache corrupt")]
    [InlineData("stamp missing")]
    [InlineData("stamp from an older build")]
    [InlineData("validator empty")]
    [InlineData("validator garbage")]
    [InlineData("validator binary")]
    [InlineData("validator huge")]
    [InlineData("validator wildcard")]
    [InlineData("validator for another table")]
    public async Task AValidatorThatCannotBeTrusted_IsNotSent_AndTheTableIsFetchedInFull(string damage)
    {
        await Seed();
        var hash = File.ReadAllText(Validator).Split('\n')[1];
        switch (damage)
        {
            case "cache missing": File.Delete(Cache); break;
            case "cache corrupt": File.WriteAllText(Cache, Table[..40]); break;
            case "stamp missing": File.Delete(Stamp); break;
            case "stamp from an older build": File.WriteAllText(Stamp, "0.1.0"); break;
            case "validator empty": File.WriteAllText(Validator, ""); break;
            case "validator garbage": File.WriteAllText(Validator, "not a tag\r\nX-Injected: 1\n" + hash); break;
            case "validator binary": File.WriteAllBytes(Validator, [0, 255, 10, 13, 0, 7]); break;
            case "validator huge": File.WriteAllText(Validator, "\"" + new string('a', 100_000) + "\"\n" + hash); break;
            case "validator wildcard": File.WriteAllText(Validator, "*\n" + hash); break;
            case "validator for another table": File.WriteAllText(Validator, ETag + "\n" + new string('0', 64)); break;
        }

        // A server that would say "not modified" to anything conditional: the full body must be asked for.
        _server.Reply = request => request.Contains("If-None-Match") ? Server.NotModified() : Server.Ok(Table, ETag);

        await Refresh();

        Assert.DoesNotContain("If-None-Match", Assert.Single(_server.Requests));
        Assert.Equal(Table, File.ReadAllText(Cache));
        Assert.True(ProfileCatalog.IsRemoteCacheCurrent(Cache, UpdateService.CurrentVersion));

        // ... and the next start is conditional again, so a damaged file costs one full fetch, not one per start.
        _server.Requests.Clear();
        Assert.True((await Refresh()).Unchanged);
        Assert.Contains("If-None-Match", Assert.Single(_server.Requests));
    }

    [Fact]
    public async Task ACacheFromAnOlderBuild_IsInstalledAgain_EvenWhenTheTextIsTheSame()
    {
        await Seed();
        File.WriteAllText(Stamp, "0.1.0");

        Assert.True((await Refresh()).Saved);
    }

    [Fact]
    public async Task AnUnaskedNotModified_IsAFailure_AndIsNotRetried()
    {
        _server.Reply = _ => Server.NotModified();

        var result = await Refresh();

        Assert.False(result.Saved);
        Assert.False(result.Unchanged);
        Assert.Single(_server.Requests);
        Assert.False(File.Exists(Cache));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADroppedConnection_KeepsTheOldTableAndValidator(bool gzip)
    {
        await Seed();
        var before = File.ReadAllText(Validator);
        var whole = Server.Ok(NewTable, "\"v2\"", gzip);
        _server.Reply = _ => whole[..^20];

        var result = await Refresh();

        Assert.False(result.Saved);
        Assert.False(result.Unchanged);
        Assert.Equal(before, File.ReadAllText(Validator));
        AssertNothingWritten();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABodyOverTheCapOnceDecompressed_IsRefused(bool gzip)
    {
        await Seed();
        // 64 MB of spaces is a few tens of KB compressed: well under the cap on the wire.
        var huge = Server.Ok(new string(' ', gzip ? 64 * 1024 * 1024 : RemoteProfiles.MaximumBytes + 1), "\"v2\"", gzip);
        _server.Reply = _ => huge;

        var result = await Refresh();

        Assert.False(result.Saved);
        Assert.Contains(
            gzip ? $"more than {RemoteProfiles.MaximumBytes}" : $"offered {RemoteProfiles.MaximumBytes + 1}",
            result.Reason);
        AssertNothingWritten();
    }

    [Theory]
    [InlineData("never answers")]
    [InlineData("stalls mid-body")]
    public async Task ASilentServer_IsAbandonedAtTheDeadline(string behaviour)
    {
        await Seed();
        _server.Reply = _ => behaviour == "never answers" ? [] : Server.Ok(NewTable, "\"v2\"")[..^20];
        _server.Hold = true;

        var started = DateTime.UtcNow;
        var result = await Refresh(TimeSpan.FromMilliseconds(500));

        Assert.False(result.Saved);
        Assert.Contains("timed out", result.Reason);
        Assert.InRange(DateTime.UtcNow - started, TimeSpan.Zero, TimeSpan.FromSeconds(8));
        AssertNothingWritten();
    }

    [Fact]
    public async Task Offline_KeepsEverything()
    {
        await Seed();
        _server.Dispose();

        var result = await Refresh();

        Assert.False(result.Saved);
        AssertNothingWritten();
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task TheWindow_RescansOnlyForAChangedTable_SoAnUnchangedOneKeepsDisabledCapabilitiesOff(
        bool changed, int expectedRescans)
    {
        await Seed();
        _server.Reply = _ => Server.Ok(changed ? NewTable : Table, ETag);

        var settings = new AppSettings();
        settings.DisabledCapabilities.Add(ReadBackPolicy.FanSpeed);
        settings.CapabilitySessionFailures[ReadBackPolicy.FanSpeed] = ReadBackPolicy.SessionsBeforePermanentDisable;
        var policy = new ReadBackPolicy(settings, _ => Task.CompletedTask);
        var rescan = new PolicyRescan(policy);
        using var vm = new MainViewModel(
            settings, new IdleController(), rescan.Snapshot, Path.Combine(_dir, "settings.json"),
            rescan: rescan, powerState: () => (true, 80));
        vm.RemoteProfileRefresh = () => Refresh();

        await vm.RefreshRemoteProfilesAsync();

        // A changed table rescans as before, and a rescan clears the counters.
        Assert.Equal(!changed, policy.IsPermanentlyDisabled(ReadBackPolicy.FanSpeed));
        Assert.Equal(expectedRescans, rescan.Resets);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task AnUnchangedTableRescansOnlyWhenTheHardwareAnswersDiffer(bool differs, int expectedRescans)
    {
        await Seed();
        _server.Reply = _ => Server.Ok(Table, ETag);

        var settings = new AppSettings();
        var rescan = new PolicyRescan(new ReadBackPolicy(settings, _ => Task.CompletedTask)) { Differs = differs };
        using var vm = new MainViewModel(
            settings, new IdleController(), rescan.Snapshot, Path.Combine(_dir, "settings.json"),
            rescan: rescan, powerState: () => (true, 80));
        vm.RemoteProfileRefresh = () => Refresh();

        await vm.RefreshRemoteProfilesAsync();

        Assert.Equal(1, rescan.Checks);
        Assert.Equal(expectedRescans, rescan.Resets);
    }

    [Fact]
    public void ProbesAreTheSameWhenOnlyTheirDetailOrOrderDiffers()
    {
        static CapabilitySnapshot Of(params (string Name, HardwareProbeOutcome Outcome, string Detail)[] rows) => new()
        {
            Capabilities = rows.Select(r => new HardwareProbeResult
            {
                Capability = r.Name, Outcome = r.Outcome, Detail = r.Detail
            }).ToList()
        };

        var saved = Of(("a", HardwareProbeOutcome.Supported, "3 ms"), ("b", HardwareProbeOutcome.Unknown, ""));

        Assert.True(CapabilityProbe.SameAnswers(saved,
            Of(("b", HardwareProbeOutcome.Unknown, ""), ("a", HardwareProbeOutcome.Supported, "9 ms"))));
        Assert.False(CapabilityProbe.SameAnswers(saved,
            Of(("a", HardwareProbeOutcome.Supported, "3 ms"), ("b", HardwareProbeOutcome.Supported, ""))));
        Assert.False(CapabilityProbe.SameAnswers(saved, saved with { WmiBatteryChargeLimitPresent = false }));
        Assert.False(CapabilityProbe.SameAnswers(saved, saved with { WmiMuxSignal = true }));
    }

    private sealed class PolicyRescan(ReadBackPolicy policy) : IRescannableBackend
    {
        public int Resets { get; private set; }
        public int Checks { get; private set; }
        public bool Differs { get; init; }

        public Task<bool> HardwareChangedSinceLaunchSnapshotAsync()
        {
            Checks++;
            return Task.FromResult(Differs);
        }

        public void ResetReadBackCounters()
        {
            Resets++;
            policy.ResetAll();
        }

        public IPlatformSnapshot Snapshot { get; } = new PlainSnapshot();
        public bool PermissionHintRaised => false;
    }

    private sealed class PlainSnapshot : IPlatformSnapshot
    {
        public DeviceIdentity Identity { get; } = new() { Manufacturer = "Acer", Model = "Nitro AN16-61" };
        public string Tier => "wmi";
        public bool NeedsUdevRule => false;
        public IReadOnlyList<string> Notes { get; } = Array.Empty<string>();
        public bool NegativeAnswersAreConclusive => false;
        public string BuildHardwareReport(HardwareReportContext? context = null) => "";
    }

    private sealed class IdleController : IHardwareController
    {
        public string BackendName => "WMI";
        public bool IsAvailable => false;
        public Task<bool> EnsureConnectedAsync() => Task.FromResult(false);
        public Task<HardwareCapabilities> GetCapabilitiesAsync() => Task.FromResult(HardwareCapabilities.Unknown);
        public Task<MonitorData?> GetMonitorDataAsync() => Task.FromResult<MonitorData?>(null);
        public Task<OperatingMode?> GetOperatingModeAsync() => Task.FromResult<OperatingMode?>(null);
        public Task<bool> SetOperatingModeAsync(OperatingMode mode) => Task.FromResult(false);
        public Task<GpuOperatingMode?> GetGpuModeAsync() => Task.FromResult<GpuOperatingMode?>(null);
        public Task<bool> SetGpuModeAsync(GpuOperatingMode mode) => Task.FromResult(false);
        public Task<int?> GetGpuModeCapabilityAsync() => Task.FromResult<int?>(null);
        public Task<FanMode?> GetFanModeAsync() => Task.FromResult<FanMode?>(null);
        public Task<bool> SetFanModeAsync(FanMode mode, int cpuPercent = -1, int gpuPercent = -1) => Task.FromResult(false);
        public Task<LightingConfig?> GetLightingConfigAsync() => Task.FromResult<LightingConfig?>(null);
        public Task<bool> SetLightingAsync(string effect, int brightness, int speed, int direction, string primaryColor, string[]? zoneColors) => Task.FromResult(false);
        public Task<bool> TurnOffLightingAsync() => Task.FromResult(false);
        public Task<bool?> GetBacklightTimeoutAsync() => Task.FromResult<bool?>(null);
        public Task<bool> SetBacklightTimeoutAsync(bool enable30s) => Task.FromResult(false);
        public Task<BatteryChargeMode?> GetBatteryChargeModeAsync() => Task.FromResult<BatteryChargeMode?>(null);
        public Task<bool> SetBatteryChargeModeAsync(BatteryChargeMode mode) => Task.FromResult(false);
        public Task<bool?> GetCoolBoostAsync() => Task.FromResult<bool?>(null);
        public Task<bool> SetCoolBoostAsync(bool on) => Task.FromResult(false);
        public Task<bool> SetWinKeyLockAsync(bool enabled) => Task.FromResult(false);
        public void Dispose() { }
    }

    /// <summary>The production client asks the real host; this sends the same request to the loopback server instead.</summary>
    private sealed class ToLoopback(int port, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.RequestUri = new Uri($"http://127.0.0.1:{port}{request.RequestUri!.PathAndQuery}");
            return base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>One request per connection, answered with exactly the bytes the test gives, then closed.</summary>
    private sealed class Server : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();

        public Server()
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptAsync);
        }

        public int Port { get; }
        public Func<string, byte[]> Reply { get; set; } = _ => [];
        public bool Hold { get; set; }
        public List<string> Requests { get; } = new();

        public static byte[] NotModified() =>
            Encoding.ASCII.GetBytes($"HTTP/1.1 304 Not Modified\r\nETag: {ETag}\r\nConnection: close\r\n\r\n");

        public static byte[] Ok(string text, string etag, bool gzip = false)
        {
            var body = Encoding.UTF8.GetBytes(text);
            if (gzip)
            {
                using var packed = new MemoryStream();
                using (var zip = new GZipStream(packed, CompressionLevel.Optimal, leaveOpen: true)) zip.Write(body);
                body = packed.ToArray();
            }

            var head = $"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nETag: {etag}\r\nConnection: close\r\n" +
                       (gzip ? "Content-Encoding: gzip\r\n" : "") + "\r\n";
            return [.. Encoding.ASCII.GetBytes(head), .. body];
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    var connection = await _listener.AcceptTcpClientAsync(_stop.Token);
                    _ = Task.Run(() => AnswerAsync(connection));
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
        }

        private async Task AnswerAsync(TcpClient connection)
        {
            using var owned = connection;
            try
            {
                var stream = connection.GetStream();
                var request = new StringBuilder();
                var buffer = new byte[4096];
                while (!request.ToString().Contains("\r\n\r\n"))
                {
                    int read = await stream.ReadAsync(buffer, _stop.Token);
                    if (read == 0) return;
                    request.Append(Encoding.ASCII.GetString(buffer, 0, read));
                }

                lock (Requests) Requests.Add(request.ToString());
                await stream.WriteAsync(Reply(request.ToString()), _stop.Token);
                if (Hold) await Task.Delay(Timeout.Infinite, _stop.Token);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException) { }
        }

        public void Dispose()
        {
            if (_stop.IsCancellationRequested) return;
            _stop.Cancel();
            _listener.Stop();
        }
    }
}
