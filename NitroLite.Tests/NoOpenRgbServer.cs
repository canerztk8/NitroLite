using NitroLite.Core.Hardware.OpenRgb;

namespace NitroLite.Tests;

/// <summary>The OpenRGB client of a machine that runs no OpenRGB, for the tests that are about something else.</summary>
/// <remarks>
/// Windows retries a refused connection for about two seconds before it reports it, and the client stops waiting after
/// two, so every attempt against a closed port cost its test two seconds of waiting. Port 0 cannot be connected to and
/// is turned down at once, with the same <see cref="System.Net.Sockets.SocketException"/> and the same "no server"
/// answer. The refused connection itself is still tested: HalStep5Tests, LinuxSysfsBackendTests and the concurrency test in
/// ChaosAndConcurrencyTests use a closed port.
/// </remarks>
internal static class NoOpenRgbServer
{
    public static OpenRgbClient Client() => new(port: 0);
}
