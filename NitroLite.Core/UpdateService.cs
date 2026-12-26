using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NitroLite.Core;

/// <summary>A newer release found on GitHub, with everything needed to fetch and verify it.</summary>
/// <param name="HtmlUrl">
/// The release's own page on GitHub, as the API reported it. Null when the payload carried none, which is why
/// <see cref="UpdateService.ReleaseNotesUrl"/> exists rather than this being read directly.
/// </param>
public sealed record UpdateInfo(
    Version Version,
    string Tag,
    string AssetName,
    string DownloadUrl,
    string? Sha256,
    long SizeBytes,
    string? HtmlUrl = null)
{
    public string DisplayVersion => $"v{Version.Major}.{Version.Minor}.{Version.Build}";
}

/// <summary>
/// A package extracted from a verified download: the staging folder, and the SHA-256 of each file written into it,
/// keyed by its <see cref="UpdateService.PackageFiles"/> name.
/// </summary>
public sealed record StagedPackage(string Directory, IReadOnlyDictionary<string, string> Digests);

/// <summary>What <see cref="UpdateService.RecordStartupAttempt()"/> found at a windowed start.</summary>
public enum PendingUpdateState
{
    /// <summary>No update is waiting for a healthy start.</summary>
    None,

    /// <summary>An update is waiting, and this start was counted against it.</summary>
    Pending,

    /// <summary>The update kept failing to start; the previous executable is back and runs from the next launch.</summary>
    RolledBack
}

/// <summary>
/// What the startup recovery pass found: the files it put back from a backup, the leftovers it swept, and the
/// files it could not repair.
/// </summary>
/// <remarks>
/// <see cref="Failed"/> is not cosmetic. A file listed there still has its only surviving copy sitting next to it
/// under a <c>.old</c> or <c>.new</c> name, which is why the sweep is skipped entirely when the list is not empty.
/// </remarks>
public sealed record UpdateRecoveryReport(
    IReadOnlyList<string> Restored,
    IReadOnlyList<string> Removed,
    IReadOnlyList<string> Failed)
{
    /// <summary>True when the install folder needed no repair and held no leftovers.</summary>
    public bool IsClean => Restored.Count == 0 && Removed.Count == 0 && Failed.Count == 0;
}

/// <summary>
/// Checks GitHub for a newer release, downloads it, verifies the SHA-256 GitHub publishes for the asset, and swaps
/// the running executable.
/// <para>
/// Trust rests on HTTPS to api.github.com plus the digest: NitroLite is unsigned, so a compromised GitHub account
/// could publish a malicious build and this check would accept it. Two-factor authentication on the account is the
/// real protection, not this code.
/// </para>
/// <para>
/// Nothing here runs during a game session, and nothing runs at all in a development build: the caller opens the
/// release page instead.
/// </para>
/// </summary>
public static class UpdateService
{
    public const string Owner = "canerztk8";
    public const string Repository = "NitroLite";

    /// <summary>
    /// The files the release package is allowed to contain, as paths relative to the package root. Anything else is
    /// refused, not extracted. WinMemoryCleaner lives in its own folder because the app looks for it there.
    /// </summary>
    public static readonly string[] PackageFiles =
    {
        "NitroLite.exe",
        "LICENSE",
        "THIRD-PARTY-NOTICES.md",
        "tools/WinMemoryCleaner.exe",
        "tools/WinMemoryCleaner-LICENSE.txt",
        "tools/WinMemoryCleaner-source.zip"
    };

    public static string LatestReleaseApi => $"https://api.github.com/repos/{Owner}/{Repository}/releases/latest";
    public static string ReleasePageUrl => $"https://github.com/{Owner}/{Repository}/releases/latest";
    public static string NewIssueUrl => $"https://github.com/{Owner}/{Repository}/issues/new";

    /// <summary>
    /// True when <paramref name="url"/> is an absolute https address with a host. The scheme check is the point:
    /// the address comes out of a JSON payload and is handed straight to the shell, so anything that is not https
    /// (<c>file:</c>, <c>http:</c>, a bare path, a <c>javascript:</c> URL) must never reach the browser.
    /// </summary>
    /// <remarks>
    /// This is the check for a link the user opens. Anything the app itself fetches goes through
    /// <see cref="IsTrustedDownloadUrl"/> instead, which pins the host as well.
    /// </remarks>
    public static bool IsSafeHttpsUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.Length > 0;

    /// <summary>
    /// The only hosts the updater will fetch from. Exact matches, never suffixes: a suffix check would accept
    /// <c>evil-github.com</c>, and the point of the list is that a payload cannot steer the download elsewhere.
    /// </summary>
    /// <remarks>
    /// <c>objects.githubusercontent.com</c> and <c>release-assets.githubusercontent.com</c> are here because GitHub
    /// answers a release download with a redirect to one of them; without them every update would be refused.
    /// </remarks>
    public static readonly string[] TrustedHosts =
    {
        "github.com",
        "api.github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com"
    };

    /// <summary>True when <paramref name="host"/> is one of <see cref="TrustedHosts"/>.</summary>
    public static bool IsTrustedHost(string? host) =>
        host is { Length: > 0 } && TrustedHosts.Contains(host, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// True when <paramref name="url"/> is an absolute https address on a trusted host. Every hop of a download is
    /// checked against this, including each redirect: a redirect is the one place an address can change after it was
    /// validated, and the default <see cref="HttpClient"/> follows one to any host at all.
    /// </summary>
    public static bool IsTrustedDownloadUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && IsTrustedHost(uri.Host);

    /// <summary>
    /// The page the release-notes button opens: the release's own page when GitHub reported a usable one, and the
    /// repository's releases list otherwise. A pending update always has a page to show, so the button never opens
    /// nothing.
    /// </summary>
    public static string ReleaseNotesUrl(UpdateInfo? info) =>
        info?.HtmlUrl is { } url && IsSafeHttpsUrl(url) ? url : ReleasePageUrl;

    /// <inheritdoc cref="ReleaseNotesUrl(UpdateInfo?)"/>
    public static string ReleaseNotesUrl(UpdateCheckResult? result) =>
        result?.ReleaseNotesUrl is { } url && IsSafeHttpsUrl(url) ? url : ReleasePageUrl;

    /// <summary>
    /// True when NitroLite runs from the published single-file package. A development build has a real assembly
    /// path, and updating it would replace a build the developer is working on.
    /// <para>
    /// The empty string is the signal, not a fallback: the single-file host has no assembly on disk, so
    /// <see cref="System.Reflection.Assembly.Location"/> returns "". IL3000 warns about exactly that, which is why
    /// the warning is suppressed here rather than worked around.
    /// </para>
    /// </summary>
#pragma warning disable IL3000 // Assembly.Location is empty in a single-file app; that is the test.
    public static bool IsPackaged => string.IsNullOrEmpty(typeof(UpdateService).Assembly.Location);
#pragma warning restore IL3000

    /// <summary>The version this build reports, from the project file.</summary>
    public static Version CurrentVersion =>
        typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 0, 0);

    public static string CurrentVersionText
    {
        get
        {
            var v = CurrentVersion;
            return v.Build > 0 ? $"v{v.Major}.{v.Minor}.{v.Build}" : $"v{v.Major}.{v.Minor}";
        }
    }

    private static readonly HttpClient Http = CreateClient();

    /// <summary>Largest package the updater will download. The real one is a few hundred megabytes.</summary>
    public const long MaxDownloadBytes = 1024L * 1024 * 1024;

    /// <summary>How many redirects one fetch may follow before it is refused.</summary>
    private const int MaxRedirects = 5;

    private static HttpClient CreateClient()
    {
        // Redirects are followed by hand, because the host has to be checked again at every hop. With the default
        // handler a redirect from github.com to anywhere at all is followed silently, so the address that was
        // validated is not the address that gets fetched.
        var handler = new HttpClientHandler { AllowAutoRedirect = false };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        // GitHub rejects an API request without a User-Agent.
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("NitroLite", CurrentVersionText.TrimStart('v')));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    /// <summary>
    /// Fetches <paramref name="url"/>, following redirects by hand so the host can be checked again at every hop.
    /// </summary>
    private static Task<HttpResponseMessage> SendAsync(
        string url, HttpCompletionOption completionOption, CancellationToken cancellationToken) =>
        SendAsync(url, completionOption, IsTrustedDownloadUrl, cancellationToken);

    /// <inheritdoc cref="SendAsync(string, HttpCompletionOption, CancellationToken)"/>
    /// <param name="isTrusted">
    /// The host check. The public path passes <see cref="IsTrustedDownloadUrl"/>; the tests pass their own so a
    /// loopback server can stand in for GitHub without the production allowlist being widened to allow it.
    /// </param>
    internal static async Task<HttpResponseMessage> SendAsync(
        string url, HttpCompletionOption completionOption, Func<string?, bool> isTrusted,
        CancellationToken cancellationToken)
    {
        var current = url;
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!isTrusted(current))
                throw new InvalidOperationException($"Refusing to fetch from an untrusted address: {current}");

            HttpResponseMessage response;
            var request = new HttpRequestMessage(HttpMethod.Get, current);
            try
            {
                response = await Http.SendAsync(request, completionOption, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                request.Dispose();
            }

            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) return response;

            var location = response.Headers.Location;
            response.Dispose();
            if (location == null)
                throw new HttpRequestException("The server answered with a redirect and no location.");

            // A relative Location is resolved against the address that was just checked, so it stays on that host.
            current = location.IsAbsoluteUri
                ? location.ToString()
                : new Uri(new Uri(current, UriKind.Absolute), location).ToString();
        }

        throw new HttpRequestException($"The server redirected more than {MaxRedirects} times.");
    }

    /// <summary>Largest release-metadata answer the updater will read. The real one is a few tens of kilobytes.</summary>
    internal const int MaxMetadataBytes = 1024 * 1024;

    /// <summary>
    /// Reads a release-metadata answer with a byte cap, so a hostile or broken server cannot make the check buffer
    /// without limit. Throws <see cref="InvalidDataException"/> past the cap.
    /// </summary>
    internal static Task<JsonDocument> ReadMetadataAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        => ReadMetadataAsync(response, MetadataReadTimeout, cancellationToken);

    /// <summary>
    /// How long the body of a metadata answer may take. <see cref="HttpClient.Timeout"/> only covers the headers
    /// when the response is read with <see cref="HttpCompletionOption.ResponseHeadersRead"/>, so the body gets its
    /// own deadline. (The client is shared with the package download, which must not be capped at 30 s.)
    /// </summary>
    internal static readonly TimeSpan MetadataReadTimeout = TimeSpan.FromSeconds(30);

    internal static async Task<JsonDocument> ReadMetadataAsync(
        HttpResponseMessage response, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is > MaxMetadataBytes)
            throw new InvalidDataException($"The release answer is larger than {MaxMetadataBytes} bytes.");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        string? text;
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            text = await NitroLite.Core.Hardware.RemoteProfiles.ReadBoundedAsync(stream, MaxMetadataBytes, deadline.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            throw new TaskCanceledException($"The release answer did not arrive within {timeout.TotalSeconds:0} s.");
        }

        if (text == null)
            throw new InvalidDataException($"The release answer is larger than {MaxMetadataBytes} bytes.");
        return JsonDocument.Parse(text);
    }

    /// <summary>
    /// Asks GitHub for the newest release. Returns null when this build is already current, when the release has no
    /// package for this platform, or when the answer cannot be understood. Network failures throw, so the caller can
    /// tell "no update" from "could not ask".
    /// </summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken cancellationToken = default) =>
        await CheckAsync(WindowsAssetSuffix, cancellationToken).ConfigureAwait(false);

    /// <summary>The release asset each build installs from: the Windows zip by default.</summary>
    public const string WindowsAssetSuffix = "-win-x64.zip";

    /// <summary>
    /// The latest release, with the asset whose name ends in <paramref name="assetSuffix"/>: the Linux build asks for
    /// its <c>.deb</c> or <c>.rpm</c> this way.
    /// </summary>
    public static async Task<UpdateInfo?> CheckAsync(string assetSuffix, CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(LatestReleaseApi, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var document = await ReadMetadataAsync(response, cancellationToken).ConfigureAwait(false);
        return ParseRelease(document.RootElement, CurrentVersion, assetSuffix);
    }

    /// <summary>
    /// The latest release as one of three answers: current, found, or could not be checked — with the reason. Never
    /// throws, except for a cancellation the caller asked for.
    /// </summary>
    /// <remarks>
    /// <see cref="CheckAsync(string, CancellationToken)"/> returns null both for "this build is the newest" and for "the
    /// newest release has no package for this platform", and the adapters turned every network failure into the same
    /// null, so an offline or rate-limited machine was told it was up to date.
    /// </remarks>
    public static async Task<UpdateCheckOutcome> CheckForUpdateAsync(
        string assetSuffix, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(assetSuffix);

        UpdateCheckOutcome outcome;
        try
        {
            using var response = await SendAsync(LatestReleaseApi, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (status is 403 or 429)
            {
                outcome = UpdateCheckOutcome.CouldNotCheck(UpdateCheckFailure.RateLimited, $"HTTP {status}");
            }
            else if (!response.IsSuccessStatusCode)
            {
                outcome = UpdateCheckOutcome.CouldNotCheck(
                    status >= 500 ? UpdateCheckFailure.Network : UpdateCheckFailure.BadResponse, $"HTTP {status}");
            }
            else
            {
                using var document = await ReadMetadataAsync(response, cancellationToken).ConfigureAwait(false);
                outcome = ClassifyRelease(document.RootElement, CurrentVersion, assetSuffix);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            // TaskCanceledException without the caller's token is the client's own timeout.
            outcome = UpdateCheckOutcome.CouldNotCheck(UpdateCheckFailure.Network, ex.Message);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or InvalidDataException
                                       or ArgumentException or FormatException or NotSupportedException)
        {
            // InvalidOperationException is SendAsync refusing a redirect to a host that is not GitHub. The rest are an
            // answer that could not be read as one; the check is documented not to throw, so they are a failed check.
            outcome = UpdateCheckOutcome.CouldNotCheck(UpdateCheckFailure.BadResponse, ex.Message);
        }

        if (outcome.Status == UpdateCheckStatus.Failed)
            AppLog.Warn("Update could not be checked", $"{outcome.Failure}: {outcome.Detail}");
        return outcome;
    }

    /// <summary>
    /// Reads a release payload into one of the three answers. A release that is newer but has no usable package for
    /// <paramref name="assetSuffix"/> is a failure, not "current": the user is behind and has to be told so.
    /// </summary>
    public static UpdateCheckOutcome ClassifyRelease(JsonElement release, Version current, string assetSuffix)
    {
        ArgumentException.ThrowIfNullOrEmpty(assetSuffix);

        if (release.ValueKind != JsonValueKind.Object
            || !release.TryGetProperty("tag_name", out var tagElement)
            || tagElement.ValueKind != JsonValueKind.String
            || !TryParseTag(tagElement.GetString(), out var version))
        {
            return UpdateCheckOutcome.CouldNotCheck(UpdateCheckFailure.BadResponse, "The release has no readable tag.");
        }

        if (version <= Normalize(current)) return UpdateCheckOutcome.UpToDate();

        var info = ParseRelease(release, current, assetSuffix);
        return info == null
            ? UpdateCheckOutcome.CouldNotCheck(UpdateCheckFailure.NoPackage,
                $"{version} has no usable *{assetSuffix} package.")
            : UpdateCheckOutcome.FoundRelease(ToCheckResult(info));
    }

    /// <summary>The platform-independent shape of a found release, as the update card reads it.</summary>
    public static UpdateCheckResult ToCheckResult(UpdateInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        return new UpdateCheckResult(
            info.DisplayVersion,
            ReleaseNotesUrl(info),
            info.Sha256,
            info.DownloadUrl,
            info.AssetName,
            info.SizeBytes);
    }

    /// <summary>Reads a release payload. Split out so the parsing can be tested without a network call.</summary>
    public static UpdateInfo? ParseRelease(JsonElement release, Version current) =>
        ParseRelease(release, current, WindowsAssetSuffix);

    /// <summary>The same, for the asset whose name ends in <paramref name="assetSuffix"/>.</summary>
    public static UpdateInfo? ParseRelease(JsonElement release, Version current, string assetSuffix)
    {
        ArgumentException.ThrowIfNullOrEmpty(assetSuffix);

        if (release.ValueKind != JsonValueKind.Object) return null;
        if (!release.TryGetProperty("tag_name", out var tagElement) || tagElement.ValueKind != JsonValueKind.String) return null;
        var tag = tagElement.GetString() ?? "";
        if (!TryParseTag(tag, out var version)) return null;
        if (version <= Normalize(current)) return null;

        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;

        // The release's own page, for the release-notes button. Optional: a payload without it still updates, the
        // button just falls back to the releases list.
        var htmlUrl = release.TryGetProperty("html_url", out var h) && h.ValueKind == JsonValueKind.String
            ? h.GetString() : null;

        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object) continue;
            var name = asset.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            if (name == null || !name.EndsWith(assetSuffix, StringComparison.OrdinalIgnoreCase)) continue;

            var url = asset.TryGetProperty("browser_download_url", out var u) && u.ValueKind == JsonValueKind.String
                ? u.GetString() : null;
            if (string.IsNullOrWhiteSpace(url)) continue;

            // The package is downloaded and then executed. Only https on a GitHub host is acceptable: a file:// or
            // http:// address in the payload would either fail outright or fetch something the published digest was
            // never computed over, and the digest is the only thing standing between the user and a tampered build.
            if (!IsTrustedDownloadUrl(url)) continue;

            long size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var parsedSize) ? parsedSize : 0;

            // GitHub publishes "sha256:<hex>" for release assets. Without it there is nothing to verify against, and
            // an unverified executable is not something this app should install by itself.
            string? sha = null;
            if (asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String)
            {
                var digest = d.GetString() ?? "";
                const string prefix = "sha256:";
                if (digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    sha = digest[prefix.Length..].Trim().ToLowerInvariant();
            }

            return new UpdateInfo(version, tag, name, url!, sha, size, htmlUrl);
        }

        return null;
    }

    /// <summary>Accepts "v1.2.0", "1.2.0" and "v1.2".</summary>
    public static bool TryParseTag(string? tag, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(tag)) return false;
        var text = tag.Trim().TrimStart('v', 'V');
        if (!Version.TryParse(text, out var parsed)) return false;
        version = Normalize(parsed);
        return true;
    }

    /// <summary>Drops the revision so 1.2.0.0 and 1.2.0 compare equal.</summary>
    public static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(version.Build, 0));

    /// <summary>
    /// Downloads the package to a temporary file, reporting 0..1 progress. The caller verifies it before use. A
    /// failed or interrupted download leaves nothing behind.
    /// </summary>
    public static Task<string> DownloadAsync(
        UpdateInfo info, IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
        DownloadAsync(info.DownloadUrl, info.SizeBytes, progress, cancellationToken);

    /// <inheritdoc cref="DownloadAsync(UpdateInfo, IProgress{double}?, CancellationToken)"/>
    /// <remarks>
    /// The address and the expected size on their own, for a caller that holds an <see cref="UpdateCheckResult"/>
    /// rather than an <see cref="UpdateInfo"/>. The two are the only fields the download reads.
    /// </remarks>
    public static Task<string> DownloadAsync(
        string url, long sizeBytes, IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
        DownloadAsync(url, sizeBytes, progress, IsTrustedDownloadUrl, cancellationToken);

    /// <inheritdoc cref="DownloadAsync(string, long, IProgress{double}?, CancellationToken)"/>
    internal static Task<string> DownloadAsync(
        string url, long sizeBytes, IProgress<double>? progress, Func<string?, bool> isTrusted,
        CancellationToken cancellationToken)
        => DownloadAsync(url, sizeBytes, progress, isTrusted, DownloadStallTimeout, DownloadTotalTimeout, cancellationToken);

    /// <summary>
    /// How long the body of a package download may go without delivering a byte. <see cref="HttpClient.Timeout"/>
    /// ends with the headers when the response is streamed, so without this a connection that stops delivering
    /// during sleep, a network change or a dropped VPN left the download waiting for as long as the socket stayed
    /// open, with the card on "downloading" and no way out.
    /// </summary>
    internal static readonly TimeSpan DownloadStallTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long one package download may take in total, however much it progresses. The stall limit alone would let
    /// a server that sends a byte every 59 seconds hold the updater for days. An hour carries the largest package
    /// the updater accepts (1 GiB) on a connection of about 300 KB/s.
    /// </summary>
    internal static readonly TimeSpan DownloadTotalTimeout = TimeSpan.FromMinutes(60);

    /// <inheritdoc cref="DownloadAsync(string, long, IProgress{double}?, CancellationToken)"/>
    /// <remarks>
    /// The same download with its two deadlines as parameters, so a test can use milliseconds where the product
    /// uses minutes. Neither deadline is the caller's cancellation: a deadline that fires is reported as a
    /// <see cref="TimeoutException"/> with the reason, and a caller that cancels still gets the
    /// <see cref="OperationCanceledException"/> it asked for.
    /// </remarks>
    internal static async Task<string> DownloadAsync(
        string url, long sizeBytes, IProgress<double>? progress, Func<string?, bool> isTrusted,
        TimeSpan stallTimeout, TimeSpan totalTimeout, CancellationToken cancellationToken)
    {
        var target = Path.Combine(Path.GetTempPath(), $"NitroLite-update-{Guid.NewGuid():N}.zip");
        try
        {
            using var response = await SendAsync(url, HttpCompletionOption.ResponseHeadersRead, isTrusted, cancellationToken)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            // A server can declare any length it likes, and the copy loop is what actually fills the disk. Both are
            // checked: the declared length refuses an obviously oversized package before a byte is written, and the
            // running total catches a response that lies about it.
            var declared = response.Content.Headers.ContentLength;
            if (declared > MaxDownloadBytes) throw TooLarge();

            var total = declared ?? sizeBytes;

            // The two body deadlines. The total one covers the whole copy. The stall one is armed before each read and
            // disarmed after it, so it measures the network and not a slow disk write.
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(totalTimeout);
            using var stalled = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            try
            {
                await using (var source = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false))
                await using (var destination = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                {
                    var buffer = new byte[81920];
                    long copied = 0;
                    while (true)
                    {
                        stalled.CancelAfter(stallTimeout);
                        int read;
                        try
                        {
                            read = await source.ReadAsync(buffer, stalled.Token).ConfigureAwait(false);
                        }
                        finally
                        {
                            // A no-op once the source has cancelled; otherwise it stops the clock until the next read.
                            stalled.CancelAfter(Timeout.InfiniteTimeSpan);
                        }

                        if (read <= 0) break;

                        copied += read;
                        if (copied > MaxDownloadBytes) throw TooLarge();

                        await destination.WriteAsync(buffer.AsMemory(0, read), deadline.Token).ConfigureAwait(false);
                        if (total > 0) progress?.Report(Math.Clamp((double)copied / total, 0, 1));
                    }
                }
            }
            catch (OperationCanceledException ex) when (stalled.IsCancellationRequested && !deadline.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"The download stopped: no data arrived for {stallTimeout.TotalSeconds:0.#} s.", ex);
            }
            catch (OperationCanceledException ex) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"The download did not finish within {totalTimeout.TotalMinutes:0.#} minutes.", ex);
            }

            return target;
        }
        catch
        {
            CleanUp(target);
            throw;
        }
    }

    private static InvalidDataException TooLarge() =>
        new($"The package is larger than {MaxDownloadBytes / (1024 * 1024)} MB.");

    /// <summary>SHA-256 of a file, lower-case hex.</summary>
    public static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    /// <summary>True when the file's SHA-256 matches the digest GitHub published for the asset.</summary>
    public static bool VerifyDigest(string path, string? expectedSha256)
    {
        if (string.IsNullOrWhiteSpace(expectedSha256)) return false;
        try
        {
            return string.Equals(ComputeSha256(path), expectedSha256.Trim().ToLowerInvariant(), StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Extracts the package into a staging folder and returns it. Only the files in <see cref="PackageFiles"/> are
    /// written, and every entry is checked to land inside the staging folder, so a crafted archive cannot escape it.
    /// </summary>
    /// <summary>Largest single file the updater will write out of a package.</summary>
    private const long MaxEntryBytes = 512L * 1024 * 1024;

    /// <summary>Largest total the updater will write out of a package.</summary>
    private const long MaxPackageBytes = 1024L * 1024 * 1024;

    public static string ExtractToStaging(string zipPath)
    {
        using var package = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return ExtractToStaging(package, out _);
    }

    /// <summary>
    /// Verifies the downloaded package against <paramref name="expectedSha256"/> and extracts it, both from one open
    /// handle. Returns false, with nothing extracted, when the digest does not match; throws when the package itself is
    /// refused.
    /// </summary>
    /// <remarks>
    /// Verifying a path and then reopening the same path to extract it is a check and a use with a gap between them,
    /// and the package sits in %TEMP%, which every process running as the user can write to. A file swapped in that
    /// gap would be extracted under the digest of the one that was checked. Here the file is opened once with no
    /// write or delete sharing, hashed, rewound and extracted from that same handle, so the bytes that were verified
    /// are the bytes that are unpacked.
    /// <para>
    /// The staged files are in %TEMP% too, so their digests are recorded as they are written and travel in the
    /// returned <see cref="StagedPackage"/>; <see cref="InstallFromStaging(StagedPackage, string)"/> checks each one
    /// again as it copies it.
    /// </para>
    /// </remarks>
    public static bool TryExtractVerifiedToStaging(string packagePath, string? expectedSha256, out StagedPackage? staged)
    {
        staged = null;
        if (string.IsNullOrWhiteSpace(expectedSha256)) return false;

        using var package = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var actual = Convert.ToHexString(SHA256.HashData(package)).ToLowerInvariant();
        if (!string.Equals(actual, expectedSha256.Trim().ToLowerInvariant(), StringComparison.Ordinal)) return false;

        package.Position = 0;
        var directory = ExtractToStaging(package, out var digests);
        staged = new StagedPackage(directory, digests);
        return true;
    }

    private static string ExtractToStaging(Stream package, out IReadOnlyDictionary<string, string> digests)
    {
        var staging = Path.Combine(Path.GetTempPath(), $"NitroLite-stage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            digests = ExtractInto(staging, package);
            return staging;
        }
        catch
        {
            // A refused package must not leave its folder behind. Every failed update used to add an empty
            // NitroLite-stage-* to %TEMP% that nothing ever swept, so the folder is removed before the reason
            // travels up to the caller.
            CleanUp(staging);
            throw;
        }
    }

    /// <summary>
    /// Where a package entry named <paramref name="relative"/> is written under <paramref name="staging"/>, or
    /// <see cref="InvalidDataException"/> when that would be anywhere else.
    /// </summary>
    /// <remarks>
    /// The package list is checked before this, and nothing on it climbs out, so an extraction never reaches the
    /// refusal through its own entries. This is the second line behind the list, kept on its own so that it can be
    /// tested directly (Zip-Slip: an entry named <c>../../Windows/System32/evil.dll</c>).
    /// </remarks>
    internal static string ResolveStagingDestination(string staging, string relative)
    {
        // The separator is appended so that a sibling folder whose name starts with the staging name is not taken
        // for the staging folder itself.
        string stagingRoot = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
        string destination = Path.GetFullPath(Path.Combine(staging, relative));
        if (!destination.StartsWith(stagingRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Package entry escapes the staging folder: {relative}");

        return destination;
    }

    /// <summary>
    /// Unpacks a package into an already created staging folder, or throws with the reason. Returns the SHA-256 of
    /// every file written, keyed by its <see cref="PackageFiles"/> name.
    /// </summary>
    private static Dictionary<string, string> ExtractInto(string staging, Stream package)
    {
        var digests = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        using var archive = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true);

        // The release script archives the staging folder itself, so entries sit under "NitroLite/". Find the folder
        // that holds NitroLite.exe and use it as the root; a flat archive has an empty prefix.
        var exeEntry = archive.Entries.FirstOrDefault(e =>
            string.Equals(Path.GetFileName(e.FullName), "NitroLite.exe", StringComparison.OrdinalIgnoreCase));
        if (exeEntry == null) throw new InvalidDataException("NitroLite.exe is not in the package.");
        var prefix = exeEntry.FullName[..^"NitroLite.exe".Length];

        // A zip declares its uncompressed size, and a hostile or truncated one can declare gigabytes. The real
        // package is a few hundred megabytes, so anything past the cap is refused before a byte is written: a full
        // system drive is a worse outcome than a failed update.
        long totalBytes = 0;
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                continue;
            if (!entry.FullName.StartsWith(prefix, StringComparison.Ordinal)) continue;

            var relative = entry.FullName[prefix.Length..].Replace('\\', '/');
            if (relative.Length == 0) continue;
            var packageName = PackageFiles.FirstOrDefault(name => string.Equals(name, relative, StringComparison.OrdinalIgnoreCase));
            if (packageName == null)
                throw new InvalidDataException($"Unexpected file in the package: {relative}");

            if (entry.Length > MaxEntryBytes)
                throw new InvalidDataException($"Package entry is too large: {relative} ({entry.Length} bytes)");

            var destination = ResolveStagingDestination(staging, relative);

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

            // The declared length is what the archive claims, and a crafted one can claim a few kilobytes while
            // expanding to gigabytes. The bytes actually written are what is counted, as they are written, and the
            // running total is what the package cap is applied to. The digest is taken over the same bytes.
            long written = 0;
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                using (var source = entry.Open())
                using (var target = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    var buffer = new byte[81920];
                    int read;
                    while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        written += read;
                        if (written > MaxEntryBytes)
                            throw new InvalidDataException($"Package entry is too large: {relative} ({written} bytes)");
                        if (totalBytes + written > MaxPackageBytes)
                            throw new InvalidDataException($"Package expands to more than {MaxPackageBytes / (1024 * 1024)} MB.");

                        hash.AppendData(buffer, 0, read);
                        target.Write(buffer, 0, read);
                    }
                }

                digests[packageName] = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            }

            totalBytes += written;
        }

        foreach (var required in new[] { "NitroLite.exe" })
        {
            if (!File.Exists(Path.Combine(staging, required)))
                throw new InvalidDataException($"The package does not contain {required}.");
        }

        return digests;
    }

    /// <summary>
    /// Copies the staged files over the install folder, keeping the package's folder layout. Returns the path of the
    /// new executable.
    /// </summary>
    /// <remarks>
    /// The install is a two-phase commit, because a half-applied update is worse than a refused one: the old code
    /// copied the data files first and swapped the executable last, so a failure in between left a new LICENSE and
    /// a new WinMemoryCleaner next to the old NitroLite.exe, and nothing put them back.
    /// <list type="number">
    /// <item>Prepare: every staged file is copied next to its destination under a <c>.new</c> name. A failure here
    /// deletes those copies and leaves the install folder exactly as it was.</item>
    /// <item>Commit: each destination is moved aside to <c>.old</c> and its <c>.new</c> takes its place. A failure
    /// rolls every completed swap back.</item>
    /// <item>Clean up: the <c>.old</c> files go, except the executable's, which this process is still running
    /// from and the only build known to start here. It stays, under <see cref="PendingUpdateMarkerName"/>, until
    /// <see cref="MarkStartupHealthy()"/> confirms the new build; <see cref="RecordStartupAttempt()"/> puts it back
    /// when the new build keeps failing to get that far.</item>
    /// </list>
    /// </remarks>
    public static string InstallFromStaging(string staging, string installDirectory) =>
        InstallFromStaging(staging, installDirectory, expectedDigests: null);

    /// <summary>
    /// The install the updater uses: the same two-phase commit, and every staged file's SHA-256 checked against the
    /// digest recorded when it was extracted, over the very bytes that are copied into the install folder.
    /// </summary>
    /// <remarks>
    /// The staging folder is under %TEMP%, which any process running as the user can write to, and the install that
    /// follows may run with an administrator token (the app can start elevated from its logon task). A file replaced
    /// between extraction and this copy would otherwise land next to NitroLite.exe unchecked. A file that does not
    /// match, or a package file the extraction did not record, fails the prepare phase, which leaves the install
    /// folder exactly as it was.
    /// </remarks>
    public static string InstallFromStaging(StagedPackage staged, string installDirectory)
    {
        ArgumentNullException.ThrowIfNull(staged);
        return InstallFromStaging(staged.Directory, installDirectory, staged.Digests);
    }

    private static string InstallFromStaging(
        string staging, string installDirectory, IReadOnlyDictionary<string, string>? expectedDigests)
    {
        // Only a folder this class created may be installed from. Without this, a caller that passed the wrong path
        // (or a path an attacker could write to) would copy arbitrary files over the install folder.
        var stagingFull = Path.GetFullPath(staging);
        var tempRoot = Path.GetFullPath(Path.GetTempPath());
        if (!stagingFull.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(stagingFull).StartsWith("NitroLite-stage-", StringComparison.Ordinal))
        {
            throw new InvalidDataException("The staging folder is not a NitroLite staging folder.");
        }

        return InstallPackage(staging, installDirectory, expectedDigests, awaitHealthyStart: true);
    }

    /// <summary>
    /// Copies the package's own files from a running install into <paramref name="installDirectory"/>, with the same
    /// two-phase commit as an update. Nothing else in the source folder is copied, and a package file the source does
    /// not have is skipped; NitroLite.exe is required.
    /// </summary>
    /// <remarks>
    /// No pending-update marker is left: the build being copied is the one that is running, so there is no unproven
    /// build to roll back from.
    /// </remarks>
    public static string InstallCopy(string sourceDirectory, string installDirectory)
    {
        static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

        if (string.Equals(Normalize(sourceDirectory), Normalize(installDirectory), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The source and the install folder are the same.");

        return InstallPackage(sourceDirectory, installDirectory, expectedDigests: null, awaitHealthyStart: false);
    }

    private static string InstallPackage(
        string staging, string installDirectory, IReadOnlyDictionary<string, string>? expectedDigests,
        bool awaitHealthyStart)
    {
        var target = Path.Combine(installDirectory, "NitroLite.exe");

        // Only the package's own files, by their allowlisted names. Enumerating the folder instead copied whatever
        // else had appeared in it — and the folder is in %TEMP%, where any same-user process can add a DLL that the
        // next start of NitroLite.exe would then load from its own folder.
        var staged = PackageFiles
            .Select(relative => (
                Name: relative,
                Source: Path.Combine(staging, relative.Replace('/', Path.DirectorySeparatorChar)),
                Relative: relative.Replace('/', Path.DirectorySeparatorChar)))
            .Where(f => File.Exists(f.Source))
            .ToList();

        if (!staged.Any(f => string.Equals(f.Name, "NitroLite.exe", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("The staging folder does not contain NitroLite.exe.");

        if (expectedDigests != null)
        {
            // A package file the extraction did not write is not part of the verified package.
            foreach (var file in staged)
            {
                if (!expectedDigests.ContainsKey(file.Name))
                    throw new InvalidDataException($"The staged file was not part of the verified package: {file.Name}");
            }
        }

        // Phase 1 — prepare. Nothing in the install folder is touched yet.
        var prepared = new List<(string Pending, string Destination)>();
        try
        {
            foreach (var (name, source, relative) in staged)
            {
                var destination = Path.Combine(installDirectory, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                var pending = destination + ".new";
                TryDelete(pending);

                // Recorded before the copy, so a copy that fails half-way is still removed below.
                prepared.Add((pending, destination));

                if (expectedDigests != null)
                {
                    CopyDurableVerified(source, pending, expectedDigests[name], name);
                }
                else
                {
                    // Durable, not File.Copy: the commit below renames this file over the live one, and a copy that
                    // is still sitting in the write cache when the rename lands leaves a correctly named, correctly
                    // sized, zero-content executable. See AtomicFile.CopyDurable for why that is unrecoverable here.
                    AtomicFile.CopyDurable(source, pending);
                }
            }
        }
        catch
        {
            foreach (var (pending, _) in prepared) TryDelete(pending);
            throw;
        }

        // Phase 2 — commit. Each pair is recorded before the second move, so a failure between the two moves is
        // still rolled back.
        var committed = new List<(string Destination, string Backup)>();
        try
        {
            foreach (var (pending, destination) in prepared)
            {
                var backup = destination + ".old";
                // A stale backup from an earlier run is in the way. The executable's may still be the image this
                // process runs from, so it is the one case where a failed delete is tolerated.
                if (File.Exists(backup))
                {
                    if (string.Equals(destination, target, StringComparison.OrdinalIgnoreCase))
                    {
                        // Still locked: the previous update's process has not exited, or this process runs from it.
                        // Windows lets a running image be renamed but not deleted, so it is moved out of the way under
                        // a name of its own and swept at the next start. Leaving it made the move below fail with
                        // "already exists" on every try until a reboot.
                        if (!TryDelete(backup)) File.Move(backup, StaleName(backup));
                    }
                    else
                    {
                        File.Delete(backup);
                    }
                }

                if (File.Exists(destination)) File.Move(destination, backup);
                committed.Add((destination, backup));
                File.Move(pending, destination);
            }
        }
        catch
        {
            foreach (var (destination, backup) in Enumerable.Reverse(committed))
            {
                try
                {
                    if (File.Exists(destination)) File.Delete(destination);
                    if (File.Exists(backup)) File.Move(backup, destination);
                }
                catch (Exception ex)
                {
                    // A rollback that fails leaves the install folder in the state this whole method exists to
                    // prevent, so it has to be in the log even though the original exception is what the user sees.
                    AppLog.Error("Update could not be rolled back", $"{destination}: {ex.Message}");
                }
            }
            foreach (var (pending, _) in prepared) TryDelete(pending);
            throw;
        }

        // Phase 3 — clean up. The executable's backup stays until the new build has proven it can start.
        foreach (var (destination, backup) in committed)
        {
            if (string.Equals(destination, target, StringComparison.OrdinalIgnoreCase)) continue;
            TryDelete(backup);
        }

        // The previous executable is now the only build known to start on this machine. The marker keeps it from
        // being swept until the new one reports itself healthy; see RecordStartupAttempt.
        if (!awaitHealthyStart)
        {
            TryDelete(PendingMarkerPath(installDirectory));
            TryDelete(target + ".old");
        }
        else if (IsUsable(target + ".old")) WritePendingAttempts(installDirectory, 0);

        return target;
    }

    /// <summary>
    /// The file next to the executable that says an update was installed and the new build has not yet reported a
    /// healthy start. It holds the number of starts that began without reaching <see cref="MarkStartupHealthy()"/>.
    /// </summary>
    public const string PendingUpdateMarkerName = "NitroLite.exe.update-pending";

    /// <summary>
    /// How many starts of a new build may end without reaching <see cref="MarkStartupHealthy()"/> before the previous
    /// build is put back. Two, not one: a user who closes the window a moment after it opens, or a logon that is
    /// followed straight away by a shutdown, must not lose an update that works.
    /// </summary>
    public const int MaxUnconfirmedStarts = 2;

    private static string PendingMarkerPath(string installDirectory) =>
        Path.Combine(installDirectory, PendingUpdateMarkerName);

    /// <summary>True when an installed update is still waiting for its first healthy start.</summary>
    public static bool IsUpdatePending(string installDirectory) => File.Exists(PendingMarkerPath(installDirectory));

    /// <summary>Best effort: a folder the process cannot write to keeps the old behaviour, it never stops the app.</summary>
    private static void WritePendingAttempts(string installDirectory, int attempts)
    {
        try
        {
            AtomicFile.WriteAllText(PendingMarkerPath(installDirectory),
                attempts.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("The update marker could not be written", ex.Message);
        }
    }

    /// <summary>
    /// The recorded attempt count. A garbled marker (a torn write) counts as one start short of
    /// <see cref="MaxUnconfirmedStarts"/>: one more try, then the rollback still happens; an unreadable one (locked, no access) reads as zero, which errs toward keeping the new
    /// build: a rollback must never happen by accident.
    /// </summary>
    private static int ReadPendingAttempts(string installDirectory)
    {
        try
        {
            var text = File.ReadAllText(PendingMarkerPath(installDirectory)).Trim();
            return int.TryParse(text, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var attempts) ? attempts : MaxUnconfirmedStarts - 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Called once per windowed start, after the single-instance guard and before the window is built. Counts the
    /// start against a pending update and, when the new build has already failed to reach
    /// <see cref="MarkStartupHealthy()"/> <see cref="MaxUnconfirmedStarts"/> times in a row, puts the previous
    /// executable back.
    /// </summary>
    /// <remarks>
    /// The process that rolls back is still the new build: Windows lets a running image be renamed but not replaced,
    /// so it is moved aside under a stale name (swept at the next start) and the previous build takes its place. The
    /// next launch runs the build that worked. Nothing is deleted here, so the folder always keeps a working copy.
    /// <para>
    /// Not for the one-shot command-line paths: they never open a window, never reach the health mark, and would
    /// otherwise count as failed starts.
    /// </para>
    /// </remarks>
    public static PendingUpdateState RecordStartupAttempt() => RecordStartupAttempt(AppContext.BaseDirectory);

    /// <inheritdoc cref="RecordStartupAttempt()"/>
    public static PendingUpdateState RecordStartupAttempt(string installDirectory)
    {
        if (!IsUpdatePending(installDirectory)) return PendingUpdateState.None;

        var exe = Path.Combine(installDirectory, "NitroLite.exe");
        if (!IsUsable(exe + ".old"))
        {
            // Nothing to go back to, so there is nothing to wait for either.
            TryDelete(PendingMarkerPath(installDirectory));
            return PendingUpdateState.None;
        }

        var attempts = ReadPendingAttempts(installDirectory);
        if (attempts >= MaxUnconfirmedStarts && TryRollBack(installDirectory))
        {
            TryDelete(PendingMarkerPath(installDirectory));
            AppLog.Error("The update never started cleanly; the previous version was put back",
                $"unconfirmed starts={attempts}");
            return PendingUpdateState.RolledBack;
        }

        WritePendingAttempts(installDirectory, attempts + 1);
        return PendingUpdateState.Pending;
    }

    /// <summary>
    /// Called by the app once the window has been up for a few seconds: the new build works, so the previous one is no
    /// longer needed and the leftovers of the update are swept. Never throws.
    /// </summary>
    public static void MarkStartupHealthy() => MarkStartupHealthy(AppContext.BaseDirectory);

    /// <inheritdoc cref="MarkStartupHealthy()"/>
    public static void MarkStartupHealthy(string installDirectory)
    {
        try
        {
            if (!IsUpdatePending(installDirectory)) return;

            // The marker goes first: if the sweep below cannot delete a locked .old, the next start's ordinary sweep
            // takes it instead of counting another attempt against a build that already proved itself.
            if (!TryDelete(PendingMarkerPath(installDirectory))) return;
            SweepLeftovers(installDirectory);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The update leftovers could not be swept", ex.Message);
        }
    }

    /// <summary>
    /// Swaps <c>NitroLite.exe.old</c> back into place. The current executable is renamed, not deleted, and is moved
    /// back if the second rename fails, so the folder is never left without an executable.
    /// </summary>
    private static bool TryRollBack(string installDirectory)
    {
        var exe = Path.Combine(installDirectory, "NitroLite.exe");
        var backup = exe + ".old";
        string? aside = null;
        try
        {
            if (File.Exists(exe))
            {
                aside = StaleName(backup);
                File.Move(exe, aside);
            }
            File.Move(backup, exe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (aside != null && !File.Exists(exe))
            {
                try { File.Move(aside, exe); }
                catch (Exception inner) when (inner is IOException or UnauthorizedAccessException)
                {
                    AppLog.Error("The update could not be put back", $"{aside}: {inner.Message}");
                }
            }
            AppLog.Error("The previous version could not be restored", ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Copies <paramref name="source"/> to <paramref name="destination"/> durably (as <see cref="AtomicFile.CopyDurable"/>
    /// does) while hashing what is copied, and throws when the copy's digest is not <paramref name="expectedSha256"/>.
    /// </summary>
    /// <remarks>
    /// The source is opened with no write or delete sharing, so it cannot change while it is read, and the digest is
    /// computed over the bytes written to the destination — not over a separate read of the same path, which would
    /// reopen the gap this exists to close. A mismatching copy is left for the caller's cleanup, which deletes every
    /// <c>.new</c> file of a failed prepare phase.
    /// </remarks>
    private static void CopyDurableVerified(string source, string destination, string expectedSha256, string name)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using (var input = new FileStream(
                   source, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 81920, FileOptions.SequentialScan))
        using (var output = new FileStream(
                   destination, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 81920,
                   FileOptions.WriteThrough))
        {
            var buffer = new byte[81920];
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                output.Write(buffer, 0, read);
            }
            output.Flush(flushToDisk: true);
        }

        var actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"The staged file changed after it was verified: {name}");
    }

    /// <summary>Deletes a file if it is there. Returns true only when something was actually removed.</summary>
    private static bool TryDelete(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// Deletes the <c>.old</c> and <c>.new</c> files an update leaves behind. Called once at startup: by then the
    /// process that owned the executable has exited, so the delete succeeds and the install folder does not keep a
    /// stale copy. Only the package's own files are swept, so a user file that happens to end in <c>.old</c> is
    /// never touched. The previous executable is kept while an update is still waiting for its first healthy start.
    /// </summary>
    public static void CleanUpPreviousVersion() => SweepLeftovers(AppContext.BaseDirectory);

    /// <summary>
    /// Repairs an install folder an interrupted update left behind, then sweeps what is left over.
    /// </summary>
    /// <remarks>
    /// The commit phase moves each destination aside to <c>.old</c> and then moves its <c>.new</c> into place. A
    /// crash, a power cut or a forced shutdown between those two moves leaves the destination missing while the
    /// only good copy sits under <c>.old</c>; the old sweep then deleted that copy and the file was gone for good.
    /// This pass puts it back instead, and only sweeps once nothing is left half-restored.
    /// <para>
    /// A destination that exists but is empty counts as missing: a truncated copy is what a power cut during the
    /// copy leaves, and running from it is no better than running from nothing.
    /// </para>
    /// </remarks>
    public static UpdateRecoveryReport RecoverInterruptedUpdate() => RecoverInterruptedUpdate(AppContext.BaseDirectory);

    /// <inheritdoc cref="RecoverInterruptedUpdate()"/>
    public static UpdateRecoveryReport RecoverInterruptedUpdate(string installDirectory)
    {
        var restored = new List<string>();
        var failed = new List<string>();

        foreach (var relative in PackageFiles)
        {
            var path = Path.Combine(installDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
            if (IsUsable(path)) continue;

            var backup = path + ".old";
            var pending = path + ".new";

            // The backup is the last build that worked, so it wins over the half-copied new file.
            if (IsUsable(backup) && TryMove(backup, path)) { restored.Add(path); continue; }
            if (IsUsable(pending) && TryMove(pending, path)) { restored.Add(path); continue; }

            // Nothing usable to restore from. An empty leftover is garbage and the sweep below takes it; a usable
            // one that could not be moved is the only copy left, so it stays and the file is reported.
            if (IsUsable(backup) || IsUsable(pending)) failed.Add(path);
        }

        // The executable came back from its backup: the install was undone, so there is no new build left to wait for.
        var exePath = Path.Combine(installDirectory, "NitroLite.exe");
        if (restored.Contains(exePath, StringComparer.OrdinalIgnoreCase)) TryDelete(PendingMarkerPath(installDirectory));

        // Sweeping after a failed restore would delete the copy this method exists to preserve.
        var removed = failed.Count == 0 ? SweepLeftovers(installDirectory) : new List<string>();

        if (restored.Count > 0)
            AppLog.Warn("The interrupted update was recovered", string.Join(", ", restored));
        if (failed.Count > 0)
            AppLog.Error("The interrupted update could not be recovered", string.Join(", ", failed));

        return new UpdateRecoveryReport(restored, removed, failed);
    }

    /// <summary>The suffix a locked backup is renamed to, followed by a random part so two of them never collide.</summary>
    private const string StaleSuffix = ".old-stale-";

    private static string StaleName(string backup) => backup + "-stale-" + Guid.NewGuid().ToString("N")[..8];

    /// <summary>
    /// Deletes every <c>.old</c> and <c>.new</c> the package owns, and the locked backups an update had to rename
    /// aside, and reports the ones that went.
    /// </summary>
    private static List<string> SweepLeftovers(string installDirectory)
    {
        var removed = new List<string>();

        // While an update waits for its first healthy start, the previous executable is the only build known to work
        // here, and it is kept. MarkStartupHealthy lifts this; a rollback uses it.
        var keepPreviousExecutable = IsUpdatePending(installDirectory);

        foreach (var relative in PackageFiles)
        {
            var path = Path.Combine(installDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
            foreach (var suffix in new[] { ".old", ".new" })
            {
                var leftover = path + suffix;
                if (keepPreviousExecutable && suffix == ".old"
                    && string.Equals(relative, "NitroLite.exe", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (TryDelete(leftover)) removed.Add(leftover);
            }

            var folder = Path.GetDirectoryName(path);
            if (folder == null || !Directory.Exists(folder)) continue;
            try
            {
                foreach (var stale in Directory.EnumerateFiles(folder, Path.GetFileName(path) + StaleSuffix + "*"))
                {
                    if (TryDelete(stale)) removed.Add(stale);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return removed;
    }

    /// <summary>True when the file exists and holds something; a zero-byte file is a failed copy, not a file.</summary>
    private static bool IsUsable(string path)
    {
        try { return File.Exists(path) && new FileInfo(path).Length > 0; }
        catch { return false; }
    }

    /// <summary>Moves a backup into place, reporting rather than throwing so one bad file cannot stop the pass.</summary>
    private static bool TryMove(string source, string destination)
    {
        try
        {
            File.Move(source, destination, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("The update file could not be put back", $"{source}: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// What the startup sweep of crash leftovers did: how many it removed, how many another process was using (they
    /// are left for the next start), and the ones it could not remove, each with the reason.
    /// </summary>
    public sealed record LeftoverSweepReport(int Removed, int InUse, IReadOnlyList<string> Failed);

    // The three names a hard shutdown can leave behind, spelled out in full so that nothing else in either folder is
    // touched: the temporary file of an atomic write (AtomicFile), a package the updater downloaded and did not get
    // to install, and the folder it stages one in. The hex part is a Guid in the "N" form.
    private static readonly Regex AtomicWriteLeftover =
        new(@"^.*\.tmp\.[0-9a-f]{32}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex UpdateDownloadLeftover =
        new(@"^NitroLite-update-[0-9a-f]{32}\.zip$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex UpdateStagingLeftover =
        new(@"^NitroLite-stage-[0-9a-f]{32}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Ages past which an entry is a leftover rather than work in flight. A temporary file belongs to a write that
    // takes a moment, so ten minutes is far past any write that is still going, including one by another instance
    // of the app. An update is one run of the program: a day later nothing is staging in that folder.
    private static readonly TimeSpan AtomicWriteLeftoverAge = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan UpdateLeftoverAge = TimeSpan.FromDays(1);

    /// <summary>
    /// Removes what a hard shutdown left in the data folder and in %TEMP%: the temporary file of an atomic write
    /// that never got its rename, a package the updater downloaded but did not install, and the folder it staged one
    /// in. Never throws.
    /// </summary>
    /// <remarks>
    /// Called once the single-instance slot is held, so two instances never sweep the same folder at once. Only
    /// entries named exactly like ours are touched; everything else in %TEMP% belongs to somebody else.
    /// </remarks>
    public static LeftoverSweepReport SweepCrashLeftovers() =>
        SweepCrashLeftovers(AppPaths.DataDirectory, Path.GetTempPath(), DateTime.UtcNow);

    /// <summary>
    /// The same sweep over two folders the caller names, with the time to measure age against. A test passes its
    /// own three.
    /// </summary>
    /// <param name="dataDirectory">The data folder: its temporary files are removed.</param>
    /// <param name="tempDirectory">%TEMP%: its old update downloads and staging folders are removed.</param>
    /// <param name="nowUtc">The time to measure age against.</param>
    public static LeftoverSweepReport SweepCrashLeftovers(string dataDirectory, string tempDirectory, DateTime nowUtc)
    {
        int removed = 0, inUse = 0;
        var failed = new List<string>();
        var inUsePaths = new List<string>();
        var removedPaths = new List<string>();

        // The data folder, files only: the atomic write never makes a folder, so a folder with such a name is not
        // ours whatever it is called.
        var dataCutoff = nowUtc - AtomicWriteLeftoverAge;
        foreach (var path in Entries(dataDirectory))
        {
            if (!IsAFile(path) || !AtomicWriteLeftover.IsMatch(Path.GetFileName(path))) continue;
            if (!IsOlderThan(path, dataCutoff)) continue;

            switch (RemoveLeftover(path, out var reason))
            {
                case LeftoverOutcome.Removed:
                    removed++;
                    removedPaths.Add(path);
                    break;
                case LeftoverOutcome.InUse:
                    inUse++;
                    inUsePaths.Add(path);
                    break;
                default:
                    failed.Add($"{path}: {reason}");
                    break;
            }
        }

        var updateCutoff = nowUtc - UpdateLeftoverAge;
        foreach (var path in Entries(tempDirectory))
        {
            var name = Path.GetFileName(path);
            if (UpdateDownloadLeftover.IsMatch(name))
            {
                if (!IsAFile(path) || !IsOlderThan(path, updateCutoff)) continue;
            }
            else if (UpdateStagingLeftover.IsMatch(name))
            {
                if (!IsAFolder(path) || !IsOlderThan(path, updateCutoff)) continue;
            }
            else
            {
                continue;
            }

            switch (RemoveLeftover(path, out var reason))
            {
                case LeftoverOutcome.Removed:
                    removed++;
                    removedPaths.Add(path);
                    break;
                case LeftoverOutcome.InUse:
                    inUse++;
                    inUsePaths.Add(path);
                    break;
                default:
                    failed.Add($"{path}: {reason}");
                    break;
            }
        }

        // One line per outcome, with what it names. A failure is never swallowed on its own: the next start would
        // try again without anyone knowing why the folder keeps filling up.
        if (removed > 0)
        {
            AppLog.Info("Crash leftovers were removed",
                $"{removed} {(removed == 1 ? "entry" : "entries")}:{Environment.NewLine}{string.Join(Environment.NewLine, removedPaths)}");
        }

        if (inUse > 0)
        {
            AppLog.Info("Crash leftovers are still in use",
                $"{inUse} {(inUse == 1 ? "entry" : "entries")} another process is using, left for the next start:{Environment.NewLine}{string.Join(Environment.NewLine, inUsePaths)}");
        }

        if (failed.Count > 0)
        {
            AppLog.Warn("The crash leftovers could not be removed", string.Join(Environment.NewLine, failed));
        }

        return new LeftoverSweepReport(removed, inUse, failed);
    }

    /// <summary>The entries directly in a folder, or none when the folder is not there or cannot be listed.</summary>
    private static IEnumerable<string> Entries(string directory)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(directory).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    private static bool IsAFile(string path)
    {
        try { return File.Exists(path); }
        catch { return false; }
    }

    private static bool IsAFolder(string path)
    {
        try { return Directory.Exists(path); }
        catch { return false; }
    }

    /// <summary>True when the entry was last written before <paramref name="cutoffUtc"/>; a time that cannot be read is never old.</summary>
    private static bool IsOlderThan(string path, DateTime cutoffUtc)
    {
        try
        {
            return (IsAFolder(path) ? Directory.GetLastWriteTimeUtc(path) : File.GetLastWriteTimeUtc(path)) < cutoffUtc;
        }
        catch
        {
            return false;
        }
    }

    private enum LeftoverOutcome
    {
        Removed,
        InUse,
        Failed
    }

    /// <summary>
    /// Removes one entry and says how it went. Held by another process — the sharing violation a file open without
    /// sharing gives — is "in use": nothing is wrong, and the next start will find it free. Anything else is a
    /// failure with its reason, which a read-only file is: no process is going to let go of that.
    /// </summary>
    private static LeftoverOutcome RemoveLeftover(string path, out string? reason)
    {
        reason = null;
        try
        {
            // A link is not the folder it points to. Removed recursively, it would take that folder's content with it.
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                reason = "a link, which is not removed because it stands for something else";
                return LeftoverOutcome.Failed;
            }

            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            else File.Delete(path);
            return LeftoverOutcome.Removed;
        }
        catch (Exception ex)
        {
            reason = ex.Message;
            return IsHeldByAnotherProcess(path, ex) ? LeftoverOutcome.InUse : LeftoverOutcome.Failed;
        }
    }

    private static bool IsHeldByAnotherProcess(string path, Exception exception)
    {
        const int SharingViolation = unchecked((int)0x80070020);
        const int LockViolation = unchecked((int)0x80070021);
        const int AccessDenied = unchecked((int)0x80070005);

        if (exception is not (IOException or UnauthorizedAccessException)) return false;
        if (exception.HResult is SharingViolation or LockViolation) return true;
        if (exception.HResult != AccessDenied) return false;

        // Access denied is what a file open without sharing says, and also what a read-only file says. Only the
        // first is something a process lets go of.
        return !HasReadOnlyFile(path);
    }

    /// <summary>True when the entry itself is read-only, or when it is a folder with a read-only file anywhere in it.</summary>
    private static bool HasReadOnlyFile(string path)
    {
        try
        {
            if (!IsAFolder(path)) return (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0;
            foreach (var entry in Directory.EnumerateFileSystemEntries(path, "*", SearchOption.AllDirectories))
            {
                // A folder's read-only flag is the custom-folder switch of Explorer and blocks nothing; only a file's
                // does. Attributes are read with an attributes-only open, which no share mode of another process blocks.
                if (!IsAFolder(entry) && (File.GetAttributes(entry) & FileAttributes.ReadOnly) != 0) return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Removes a staging folder and a downloaded package, ignoring failures.</summary>
    public static void CleanUp(params string?[] paths)
    {
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
                else if (File.Exists(path)) File.Delete(path);
            }
            catch { }
        }
    }

    /// <summary>
    /// The prefilled GitHub issue body: version, Windows build and laptop model, nothing that identifies the user.
    /// The labels follow the UI language, because the person filing the report is the one reading this page; the
    /// language line tells the maintainer which language the report arrived in.
    /// </summary>
    public static string BuildIssueBody(string version, string windows, string model, string language)
    {
        string happened = Loc.T("Ne oldu");
        string expected = Loc.T("Ne bekliyordun");
        string steps = Loc.T("Nasıl tekrar üretilir");
        string laptop = Loc.T("Dizüstü");
        string languageLabel = Loc.T("Dil");

        var lines = new List<string>
        {
            $"**{happened}**",
            "",
            "",
            $"**{expected}**",
            "",
            "",
            $"**{steps}**",
            "1. ",
            "",
            "---",
            $"NitroLite: {version}",
            $"Windows: {windows}",
            $"{laptop}: {model}",
            $"{languageLabel}: {language}"
        };
        return string.Join("\n", lines);
    }

    /// <summary>The issue URL with the title and body filled in, ready for the browser.</summary>
    public static string BuildIssueUrl(string title, string body) =>
        $"{NewIssueUrl}?title={Uri.EscapeDataString(title)}&body={Uri.EscapeDataString(body)}";

    /// <summary>
    /// Supplies the machine model for the prefilled issue. Set once by the platform at startup: Windows reads it from
    /// <c>Win32_ComputerSystem</c>, Linux from the DMI files, and the shared code below never has to know which.
    /// </summary>
    /// <remarks>
    /// A delegate rather than a direct read because this file is compiled into the platform-independent assembly, and a
    /// <c>System.Management</c> call there would drag the WMI stack into a Linux process. Null is a legitimate state —
    /// a test that never sets it gets the localised "unknown" — so the body never carries an empty field.
    /// </remarks>
    public static Func<string?>? MachineModelProvider { get; set; }

    /// <summary>
    /// The laptop model, for the prefilled issue. A localised "unknown" when the platform cannot answer, so the body
    /// never carries an empty field.
    /// </summary>
    public static string GetMachineModel()
    {
        try
        {
            var text = MachineModelProvider?.Invoke()?.Trim();
            if (!string.IsNullOrEmpty(text)) return text;
        }
        catch
        {
            // A provider that throws is a machine whose model could not be read, which is what the fallback says.
        }

        return Loc.T("Bilinmiyor");
    }
}
