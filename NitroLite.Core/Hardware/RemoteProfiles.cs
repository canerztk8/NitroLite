using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace NitroLite.Core.Hardware;

/// <summary>What one attempt to refresh the downloaded profile table did.</summary>
/// <param name="Saved">True when a validated table was written to <see cref="RemoteProfiles.CachePath"/>.</param>
/// <param name="Reason">One line for the log: why nothing was written, or how many profiles were kept.</param>
/// <param name="ProfileCount">How many profiles the accepted document carried.</param>
public sealed record RemoteProfileResult(bool Saved, string Reason, int ProfileCount)
{
    /// <summary>True when the published table is the one already installed: nothing to write, nothing to re-probe.</summary>
    public bool Unchanged { get; init; }

    /// <summary>Nothing was written, for this reason.</summary>
    public static RemoteProfileResult Skipped(string reason) => new(false, reason, 0);
}

/// <summary>
/// Downloads the profile table published with the project and keeps it between the user's own file and the one this
/// build shipped with.
/// </summary>
/// <remarks>
/// <para>
/// The point is that a laptop nobody had when the binary was built can be supported without a new release. A table
/// published to the project's own repository is fetched once at startup, validated as strictly as the embedded one,
/// and stored atomically; the catalogue then reads three documents in priority order — user, downloaded, embedded.
/// The request is compressed and conditional, so a table that has not changed is not downloaded or written again.
/// </para>
/// <para>
/// Everything about the fetch is deliberately conservative. It is HTTPS to one host, it is bounded in size and time, it
/// never throws and never blocks the window, and a failure of any kind leaves the previous table exactly where it was.
/// A machine that is offline, behind a proxy that answers HTML, or pointing at a repository that has been renamed sees
/// no difference at all: the app starts with the profiles it already had.
/// </para>
/// <para>
/// The validation is the part that matters. A profile names fan ceilings and sensor ids, and those turn into fan
/// commands and register reads; a plausible-looking but wrong value is exactly the kind of thing this project refuses
/// to apply on a guess. So a downloaded document is accepted only when every record passes the embedded table's own
/// rules, carries at least one profile, and stays inside the plausibility window.
/// <para>
/// The published table is the project's own document, so it is allowed the catch-all record the embedded table also
/// carries. Refusing it would reject every real download, which is what the first live run of this code did; the
/// protections that matter are the pinned host, the size cap and the plausibility window, and a hand-edited user file
/// is still held to the stricter rule.
/// </para>
/// </para>
/// </remarks>
public static class RemoteProfiles
{
    /// <summary>The published table. The path is the one in this repository.</summary>
    public const string Source =
        "https://raw.githubusercontent.com/canerztk8/NitroLite/main/NitroLite.Core/Hardware/Profiles/profiles.json";

    /// <summary>Largest document this will keep. The real table is a few tens of kilobytes.</summary>
    public const int MaximumBytes = 512 * 1024;

    /// <summary>How long a refresh may take before it is abandoned.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

    private static readonly object Gate = new();
    private static HttpClient? _client;

    /// <summary>Where the accepted table is kept. Same folder as the user file.</summary>
    public static string CachePath => ProfileCatalog.RemoteProfilePath;

    /// <summary>The one host this will talk to, and only over HTTPS.</summary>
    public static bool IsTrustedSource(Uri source) =>
        source != null &&
        source.Scheme == Uri.UriSchemeHttps &&
        string.Equals(source.Host, "raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Fetches and installs the published table. Never throws: every failure is a <see cref="RemoteProfileResult"/> that
    /// says nothing was written.
    /// </summary>
    public static Task<RemoteProfileResult> RefreshAsync(CancellationToken cancellationToken = default) =>
        RefreshAsync(Client, null, RequestTimeout, cancellationToken);

    /// <summary>The same, with the client, the cache file and the deadline given, so a test can point it at a local server.</summary>
    internal static async Task<RemoteProfileResult> RefreshAsync(
        HttpClient client, string? destination, TimeSpan timeout, CancellationToken cancellationToken)
    {
        // One deadline for the whole fetch, body included. HttpClient.Timeout stops at the headers when the response
        // is read with ResponseHeadersRead, so a server that trickles the body would otherwise hold this forever.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        var token = deadline.Token;

        try
        {
            if (!Uri.TryCreate(Source, UriKind.Absolute, out var uri) || !IsTrustedSource(uri))
                return RemoteProfileResult.Skipped("the profile source is not the trusted host");

            var path = string.IsNullOrWhiteSpace(destination) ? CachePath : destination;
            var validator = ReadValidator(path);

            // Redirects are followed by hand so the host is checked at every hop: the default handler would follow
            // one to any host at all, after IsTrustedSource had only seen the first address.
            HttpResponseMessage response;
            for (var hop = 0; ; hop++)
            {
                if (!IsTrustedSource(uri))
                    return RemoteProfileResult.Skipped("the profile source redirected away from the trusted host");

                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                if (validator != null) request.Headers.IfNoneMatch.Add(validator);
                response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                    .ConfigureAwait(false);
                if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) break;

                var location = response.Headers.Location;
                response.Dispose();
                if (location == null || hop >= MaxRedirects)
                    return RemoteProfileResult.Skipped("the profile source redirected without an acceptable target");
                uri = location.IsAbsoluteUri ? location : new Uri(uri, location);
            }

            using (response)
            {
                // Only an answer to a question that was asked: an unasked 304 falls through as a failure.
                if (response.StatusCode == HttpStatusCode.NotModified && validator != null)
                    return Unchanged(0);

                if (!response.IsSuccessStatusCode)
                    return RemoteProfileResult.Skipped($"the profile source answered {(int)response.StatusCode}");

                var declared = response.Content.Headers.ContentLength;
                if (declared is > MaximumBytes)
                    return RemoteProfileResult.Skipped($"the profile source offered {declared} bytes");

                await using var body = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                var text = await ReadBoundedAsync(body, MaximumBytes, token).ConfigureAwait(false);
                if (text == null)
                    return RemoteProfileResult.Skipped($"the profile source returned more than {MaximumBytes} bytes");

                var result = Install(text, path);
                if (result.Saved || result.Unchanged) WriteValidator(path, response.Headers.ETag, text);
                return result;
            }
        }
        catch (OperationCanceledException)
        {
            return RemoteProfileResult.Skipped("the refresh was cancelled or timed out");
        }
        catch (Exception ex)
        {
            return RemoteProfileResult.Skipped($"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private static RemoteProfileResult Unchanged(int count) =>
        new(false, "the published table has not changed", count) { Unchanged = true };

    /// <summary>Beside the cache: the server's tag for it on the first line, the cached text's hash on the second.</summary>
    private static string ValidatorPathFor(string path) => path + ".etag";

    /// <summary>A real tag is under a hundred characters; a longer one would be a request header the server refuses.</summary>
    private const int MaximumValidatorLength = 512;

    /// <summary>
    /// The tag to ask "has it changed?" with, or null for a full fetch. It is sent only while the cache is the exact
    /// text it was stored for and this build still reads that cache, so a "not modified" answer can never leave a
    /// missing, damaged or outdated table in place.
    /// </summary>
    private static EntityTagHeaderValue? ReadValidator(string path)
    {
        try
        {
            var file = new FileInfo(ValidatorPathFor(path));
            if (!file.Exists || file.Length > MaximumValidatorLength ||
                !ProfileCatalog.IsRemoteCacheCurrent(path, UpdateService.CurrentVersion))
                return null;

            var lines = File.ReadAllText(file.FullName).Split('\n');
            return lines.Length == 2 && EntityTagHeaderValue.TryParse(lines[0], out var tag) &&
                   tag.Tag != "*" && lines[1] == Fingerprint(BoundedTextFile.ReadAllText(path))
                ? tag
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Stores the tag for the installed text. Failing only means the next fetch is a full one.</summary>
    private static void WriteValidator(string path, EntityTagHeaderValue? tag, string text)
    {
        if (tag == null) return;
        try
        {
            var file = ValidatorPathFor(path);
            var contents = $"{tag}\n{Fingerprint(text)}";
            if (BoundedTextFile.TryReadAllText(file) != contents) AtomicFile.WriteAllText(file, contents);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The profile table's validator could not be written", ex.Message);
        }
    }

    private static string Fingerprint(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>How many redirects one refresh may follow.</summary>
    private const int MaxRedirects = 3;

    /// <summary>
    /// Reads at most <paramref name="maximumBytes"/> from <paramref name="source"/> as UTF-8 text, or returns null as
    /// soon as the stream holds more. Nothing past the cap is buffered: a server that ignores Content-Length cannot
    /// make this allocate more than the cap.
    /// </summary>
    internal static async Task<string?> ReadBoundedAsync(Stream source, int maximumBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);

        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await source.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > maximumBytes) return null;
            buffer.Write(chunk, 0, read);
        }

        buffer.Position = 0;
        using var reader = new StreamReader(buffer, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Validates a document and, when it is entirely acceptable, writes it to <paramref name="destination"/> (the cache
    /// by default) in one atomic step. A rejected document leaves whatever was there untouched, and so does a document
    /// that is already installed and current.
    /// </summary>
    public static RemoteProfileResult Install(string? json, string? destination = null)
    {
        if (string.IsNullOrWhiteSpace(json))
            return RemoteProfileResult.Skipped("the downloaded document was empty");

        if (!ProfileCatalog.Validate(json, out var count, out var rejections))
        {
            var first = rejections.Count > 0 ? rejections[0] : "no profiles";
            return RemoteProfileResult.Skipped($"the downloaded table was rejected ({first})");
        }

        try
        {
            var path = string.IsNullOrWhiteSpace(destination) ? CachePath : destination;

            // A cache from an older build is ignored by the catalogue, so installing the same text again does change
            // what is in use.
            if (ProfileCatalog.IsRemoteCacheCurrent(path, UpdateService.CurrentVersion) &&
                BoundedTextFile.TryReadAllText(path) == json)
                return Unchanged(count);

            AtomicFile.WriteAllText(path, json);

            // The version of the app that accepted the table, so a later build can tell a cache that predates its own
            // embedded table from one fetched since. Written after the table: a crash between the two leaves an older
            // or missing stamp, which only makes the catalogue ignore the cache until the next refresh.
            AtomicFile.WriteAllText(ProfileCatalog.RemoteStampPathFor(path), ProfileCatalog.CurrentAppVersionText);
            return new RemoteProfileResult(true, $"{count} profiles kept", count);
        }
        catch (Exception ex)
        {
            return RemoteProfileResult.Skipped($"the table could not be written ({ex.GetType().Name})");
        }
    }

    /// <summary>
    /// AllowAutoRedirect off: the refresh follows redirects itself, checking the host at every hop. Decompression on:
    /// the size cap then counts decompressed bytes, which is what <see cref="ReadBoundedAsync"/> reads.
    /// </summary>
    internal static HttpClientHandler CreateHandler() =>
        new() { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All };

    /// <summary>The shared client, created once and only when a refresh actually runs.</summary>
    private static HttpClient Client
    {
        get
        {
            lock (Gate)
            {
                return _client ??= new HttpClient(CreateHandler())
                {
                    Timeout = RequestTimeout
                };
            }
        }
    }
}
