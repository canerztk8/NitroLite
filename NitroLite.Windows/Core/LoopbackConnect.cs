using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Win32;

namespace NitroLite.Core;

/// <summary>
/// Opens a loopback TCP connection to an Acer service that may not be there. Windows retries a refused SYN for about
/// two seconds before it reports the refusal, once per address family, and the controls wait behind that.
/// </summary>
internal static class LoopbackConnect
{
    private const int SioTcpInitialRto = unchecked((int)0x98000011);

    // TCP_INITIAL_RTO_PARAMETERS: Rtt unspecified, MaxSynRetransmissions = TCP_INITIAL_RTO_NO_SYN_RETRANSMISSIONS.
    private static readonly byte[] NoSynRetransmissions = { 0xFF, 0xFF, 0xFE, 0x00 };

    /// <summary>
    /// <see cref="TcpClient.ConnectAsync(string, int, CancellationToken)"/>, except that a port nothing listens on
    /// fails at once when no service is going to open it. A listener whose accept queue is full refuses in the same
    /// way, so a failure on a port that has a listener is tried again with Windows' own retries.
    /// </summary>
    /// <param name="mayBeStarting">
    /// True while the service behind the port is installed and enabled. Its port opens some time after the service
    /// does, at sign-in above all, and Windows' retries are what get through then.
    /// </param>
    public static async Task<TcpClient> ConnectAsync(string host, int port, Func<bool> mayBeStarting,
        CancellationToken token)
    {
        var client = new TcpClient();
        try
        {
            if (!mayBeStarting() && TrySkipSynRetries(client.Client))
            {
                try
                {
                    await client.ConnectAsync(host, port, token).ConfigureAwait(false);
                    return client;
                }
                catch (SocketException) when (HasListener(port))
                {
                    client.Dispose();
                    client = new TcpClient();
                }
            }

            await client.ConnectAsync(host, port, token).ConfigureAwait(false);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <summary>Installed and not disabled. True when that cannot be read, which keeps the normal connect.</summary>
    internal static bool ServiceEnabled(string name)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}");
            return key != null && key.GetValue("Start") is not 4; // SERVICE_DISABLED
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return true;
        }
    }

    /// <summary>False when Windows rejects the option; the socket is then as it was and connects the normal way.</summary>
    internal static bool TrySkipSynRetries(Socket socket)
    {
        // Older builds do not know the "no retransmissions" value and could read it as a count.
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 16299)) return false;

        try
        {
            socket.IOControl(SioTcpInitialRto, NoSynRetransmissions, null);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static bool HasListener(int port)
    {
        try
        {
            return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port);
        }
        catch (NetworkInformationException)
        {
            return true; // cannot tell: connect the normal way
        }
    }
}
