using System.Net;
using NitroLite.Core.Hardware.Diagnostics;
using NitroLite.Windows;
using Xunit;

namespace NitroLite.Tests;

/// <summary>Small safety fixes of the 1.4.1 pack that have no better home. No hardware is touched.</summary>
public sealed class V141SafeFixesTests
{
    [Fact]
    public void TheDiagnosticClientHandler_NeverFollowsARedirect()
    {
        using var handler = HardwareDiagnosticClient.CreateHandler();
        Assert.False(handler.AllowAutoRedirect);
    }

    [Theory]
    [InlineData(HttpStatusCode.MovedPermanently, true)]
    [InlineData(HttpStatusCode.Found, true)]
    [InlineData(HttpStatusCode.TemporaryRedirect, true)]
    [InlineData(HttpStatusCode.Accepted, false)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    public void ARedirectStatus_IsRecognised(HttpStatusCode status, bool expected) =>
        Assert.Equal(expected, HardwareDiagnosticClient.IsRedirect(status));

    [Theory]
    [InlineData(0u, 24u, 0u, false)]
    [InlineData(23u, 24u, 0u, false)]
    [InlineData(24u, 24u, 0u, true)]
    [InlineData(24u, 24u, 16u, false)]
    [InlineData(39u, 24u, 16u, false)]
    [InlineData(40u, 24u, 16u, true)]
    [InlineData(uint.MaxValue, 24u, 16u, true)]
    public void ARawInputBuffer_MustHoldTheHeaderAndTheRecordBeforeItIsRead(uint size, uint header, uint payload, bool fits) =>
        Assert.Equal(fits, WindowsNitroKeyListener.RawInputFits(size, header, payload));
}
