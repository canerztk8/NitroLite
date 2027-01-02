using System.IO;
using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NitroLite.Core;

/// <summary>
/// Minimal client for the AcerCCAgent WebSocket service (wss://localhost:4343), used the same way NitroSense
/// does to read and change the battery charge limit. The handshake proves to the agent that the caller speaks
/// its protocol: the request carries {Question, Key} encrypted with key A, and the agent answers with the
/// question encrypted with key B (AES-128-ECB, PKCS7, Base64 — CryptoJS defaults). Both keys are the constants
/// shipped inside NitroSense.
/// </summary>
/// <remarks>
/// Writing C:\ProgramData\Acer\CC\settings.json (what NitroLite used to do) does not change the limit: the agent
/// reports its own value, and that file even held the opposite value on the test machine.
/// </remarks>
public class CareCenterClient
{
    public const string Endpoint = "wss://localhost:4343";
    internal const string KeyA = "A6052DC8A6E44210";
    internal const string KeyB = "AB252AB73BED1CDB";
    internal const string Question = "AcerCareCenterFunctionalityTests_HandshakingQuestion";
    private const string BatteryHealthyCommand = "BatteryHealthy";

    private const int PacketAuth = 1;
    private const int PacketRequest = 2;
    private const int PacketResponse = 3;
    private const int PacketError = 9;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    public string? LastError { get; private set; }

    private readonly Uri _endpoint;
    private readonly Func<bool> _serviceEnabled;

    public CareCenterClient() : this(new Uri(Endpoint))
    {
    }

    /// <summary>For the tests, which stand a fake agent on an ephemeral port. Nothing in the product passes them.</summary>
    internal CareCenterClient(Uri endpoint, Func<bool>? serviceEnabled = null)
    {
        _endpoint = endpoint;
        _serviceEnabled = serviceEnabled ??
                          (() => LoopbackConnect.ServiceEnabled(Hardware.CareCenterProbe.ServiceName));
    }

    /// <summary>
    /// True when the agent presented a certificate other than the one trusted on first use. The connection is
    /// refused, which is right, but the certificate can rotate with an Acer update, so the page offers a way to
    /// trust the new one instead of leaving the battery limit broken with no explanation.
    /// </summary>
    public bool CertificateMismatch { get; private set; }

    /// <summary>
    /// Drops the stored thumbprint so the next connection trusts whatever the agent presents. Returns false when the
    /// pin file could not be removed, which is what a read-only data folder does.
    /// </summary>
    public bool ForgetPinnedCertificate()
    {
        CertificateMismatch = false;
        try
        {
            var path = AppPaths.GetDataFile(CertificatePinFile);
            if (File.Exists(path)) File.Delete(path);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn("The Care Center certificate pin could not be removed", ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Turns a reported charge mode into what the battery page shows. A null mode means the agent did not answer,
    /// so the limit is not controllable here and the checkbox must not claim it is.
    /// </summary>
    public static ChargeLimitUiState DescribeChargeLimit(BatteryChargeMode? mode) =>
        mode.HasValue
            ? new ChargeLimitUiState(true, mode.Value == BatteryChargeMode.Optimized80)
            : new ChargeLimitUiState(false, false);

    public virtual async Task<BatteryChargeMode?> GetBatteryChargeModeAsync()
    {
        var result = await RunAsync(new JsonObject
        {
            ["PacketType"] = PacketRequest,
            ["Version"] = 1,
            ["Command"] = BatteryHealthyCommand,
            ["Action"] = "Get"
        });

        var value = TryGetResultValue(result);
        return value.HasValue && Enum.IsDefined(typeof(BatteryChargeMode), value.Value)
            ? (BatteryChargeMode)value.Value
            : null;
    }

    /// <summary>Sets the mode and reads it back; returns true only if the agent now reports the requested mode.</summary>
    public virtual async Task<bool> SetBatteryChargeModeAsync(BatteryChargeMode mode)
    {
        var result = await RunAsync(new JsonObject
        {
            ["PacketType"] = PacketRequest,
            ["Version"] = 1,
            ["Command"] = BatteryHealthyCommand,
            ["Action"] = "Set",
            ["Param1"] = (int)mode
        });
        if (result == null) return false;

        var readBack = await GetBatteryChargeModeAsync();
        if (readBack != mode)
        {
            LastError ??= Loc.T($"Care Center ayarı doğrulanamadı (okunan: {readBack?.ToString() ?? "yok"}).");
            return false;
        }
        return true;
    }

    internal static string EncryptBase64(string plain, string key)
    {
        using var aes = Aes.Create();
        aes.Key = Encoding.UTF8.GetBytes(key);
        return Convert.ToBase64String(aes.EncryptEcb(Encoding.UTF8.GetBytes(plain), PaddingMode.PKCS7));
    }

    internal static string BuildAuthData() =>
        EncryptBase64(JsonSerializer.Serialize(new { Question, Key = KeyB }), KeyA);

    internal static string ExpectedAuthAnswer() => EncryptBase64(Question, KeyB);

    internal static int? TryGetResultValue(JsonNode? response)
    {
        try { return response?["Result"]?["Value"]?.GetValue<int>(); }
        catch { return null; }
    }

    /// <summary>File holding the SHA-256 thumbprint of the agent certificate seen on first use.</summary>
    internal const string CertificatePinFile = "carecenter_cert.pin";

    /// <summary>
    /// Trust-on-first-use pin for the self-signed agent certificate. The first connection records the thumbprint;
    /// later connections must present the same one. Delete the pin file to re-trust a rotated certificate.
    /// </summary>
    private bool IsPinnedCertificate(X509Certificate certificate)
    {
        try
        {
            var thumbprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
            var path = AppPaths.GetDataFile(CertificatePinFile);
            if (File.Exists(path))
            {
                var pinned = File.ReadAllText(path).Trim();
                if (string.Equals(pinned, thumbprint, StringComparison.OrdinalIgnoreCase)) return true;
                CertificateMismatch = true;
                LastError = Loc.T("Care Center sertifikası daha önce güvenilen sertifikadan farklı; bağlantı reddedildi.");
                AppLog.Warn("The Care Center certificate pin did not match",
                    $"Expected: {pinned}{Environment.NewLine}Got: {thumbprint}{Environment.NewLine}" +
                    $"If the certificate was renewed, delete {path}.");
                return false;
            }
            // Atomic: a torn write would leave a thumbprint that never matches again, and the battery limit would
            // stay unavailable until the user found and deleted this file by hand.
            AtomicFile.WriteAllText(path, thumbprint);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Connects, performs the handshake, sends one request and returns its response (null on any failure).</summary>
    private async Task<JsonNode?> RunAsync(JsonObject request)
    {
        LastError = null;
        CertificateMismatch = false;
        using var cts = new CancellationTokenSource(Timeout);
        using var ws = new ClientWebSocket();
        // The handler ClientWebSocket would build for itself, plus a connect that reports an absent agent at once.
        // The certificate check sits on the handler because ClientWebSocket refuses its own with a supplied invoker.
        using var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.Zero,
            UseCookies = false,
            ConnectCallback = async (context, token) =>
            {
                var client = await LoopbackConnect.ConnectAsync(context.DnsEndPoint.Host, context.DnsEndPoint.Port,
                    _serviceEnabled, token).ConfigureAwait(false);
                client.NoDelay = true; // as the handler's own connect sets it
                return client.GetStream(); // owns the socket
            }
        };
        // The agent uses a self-signed certificate for localhost, so the chain cannot be validated. Pin the
        // certificate on first use instead of accepting anything: another local process that binds 4343 while
        // AcerCCAgent is stopped must not be able to answer for it.
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
        {
            if (certificate == null) return false;

            // The pin is checked even when the chain validates. A certificate that chains to a trusted root is not
            // the same thing as the certificate this machine trusted on first use: a local process that binds 4343
            // with a valid certificate of its own would otherwise answer for the agent, and the early return on
            // SslPolicyErrors.None is exactly what let it.
            return IsPinnedCertificate(certificate);
        };
        using var invoker = new HttpMessageInvoker(handler, disposeHandler: false);

        try
        {
            await ws.ConnectAsync(_endpoint, invoker, cts.Token);

            var authSession = Guid.NewGuid().ToString();
            await SendAsync(ws, new JsonObject
            {
                ["PacketType"] = PacketAuth,
                ["Session"] = authSession,
                ["Version"] = 1,
                ["Data"] = BuildAuthData()
            }, cts.Token);

            var auth = await ReceiveAsync(ws, cts.Token);
            if (auth?["PacketType"]?.GetValue<int>() != PacketAuth ||
                auth["Data"]?.GetValue<string>() != ExpectedAuthAnswer())
            {
                LastError = Loc.T("Care Center el sıkışması başarısız.");
                return null;
            }

            var session = Guid.NewGuid().ToString();
            request["Session"] = session;
            await SendAsync(ws, request, cts.Token);

            while (true)
            {
                var msg = await ReceiveAsync(ws, cts.Token);
                if (msg == null)
                {
                    LastError = Loc.T("Care Center bağlantısı kapandı.");
                    return null;
                }
                if (msg["Session"]?.GetValue<string>() != session) continue; // Notify / unrelated packets

                int type = msg["PacketType"]?.GetValue<int>() ?? 0;
                if (type == PacketResponse) return msg;
                if (type == PacketError)
                {
                    LastError = Loc.T($"Care Center hata kodu: {msg["ErrorCode"]}");
                    return null;
                }
            }
        }
        catch (OperationCanceledException)
        {
            LastError = Loc.T("Care Center yanıt vermedi (zaman aşımı).");
            return null;
        }
        catch (Exception ex)
        {
            LastError = Loc.T($"Care Center hizmetine (AcerCCAgent) bağlanılamadı: {ex.Message}");
            return null;
        }
        finally
        {
            if (ws.State == WebSocketState.Open)
            {
                // Never wait on the peer's Close frame without a bound: an agent that stops answering would
                // otherwise hang this call (and the caller's finally block) forever.
                using var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, null, closeCts.Token); }
                catch { try { ws.Abort(); } catch { } }
            }
        }
    }

    private static Task SendAsync(ClientWebSocket ws, JsonNode packet, CancellationToken token) =>
        ws.SendAsync(Encoding.UTF8.GetBytes(packet.ToJsonString()), WebSocketMessageType.Text, true, token);

    private static async Task<JsonNode?> ReceiveAsync(ClientWebSocket ws, CancellationToken token)
    {
        var buffer = new byte[16 * 1024];
        using var ms = new System.IO.MemoryStream();
        while (true)
        {
            var r = await ws.ReceiveAsync(buffer, token);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buffer, 0, r.Count);
            if (ms.Length > 1024 * 1024) return null;
            if (r.EndOfMessage) break;
        }
        try { return JsonNode.Parse(ms.ToArray()); }
        catch { return null; }
    }
}
