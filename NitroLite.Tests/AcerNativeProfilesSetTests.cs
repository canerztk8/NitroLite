using NitroLite.Core;
using NitroLite.Core.Hardware.Wmi;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The pipe write's own pre-read (issue 3): whether the service already reported the target before the write, and the
/// log title that follows. The pipe is replaced by a script; nothing is connected.
/// </summary>
[Collection("AcerPipeSeam")]
public sealed class AcerNativeProfilesSetTests : IDisposable
{
    private readonly List<NativeProfileLog.SetTrace> _traces = new();

    public AcerNativeProfilesSetTests()
    {
        AcerNativeProfiles.TraceSeam = _traces.Add;
    }

    public void Dispose()
    {
        AcerNativeProfiles.ExchangeSeam = null;
        AcerNativeProfiles.TraceSeam = null;
    }

    private static void Script(params NativeReply[] replies)
    {
        var queue = new Queue<NativeReply>(replies);
        AcerNativeProfiles.ExchangeSeam = _ => Task.FromResult(queue.Count > 1 ? queue.Dequeue() : queue.Peek());
    }

    [Fact]
    public async Task PreReadOnTheTarget_IsAnEcho_AndTheTitleDoesNotClaimTheModeWasSet()
    {
        Script(NativeReply.Ok(0x500), NativeReply.Ok(0), NativeReply.Ok(0x500));

        var result = await AcerNativeProfiles.SetDetailedAsync(OperatingMode.Turbo, AcerNativeProfiles.OpModeRoute);

        Assert.Equal(new PipeModeResult(true, true), result);
        Assert.Equal("Operating mode request accepted (Acer pipe)", Assert.Single(_traces).Title);
    }

    [Fact]
    public async Task PreReadOnAnotherMode_IsNotAnEcho()
    {
        Script(NativeReply.Ok(0x100), NativeReply.Ok(0), NativeReply.Ok(0x500));

        var result = await AcerNativeProfiles.SetDetailedAsync(OperatingMode.Turbo, AcerNativeProfiles.OpModeRoute);

        Assert.Equal(new PipeModeResult(true, false), result);
        Assert.Equal("Operating mode set (Acer pipe)", Assert.Single(_traces).Title);
    }

    [Fact]
    public async Task UnreadablePreRead_IsNotApplied_AndNotAnEcho()
    {
        Script(NativeReply.Fail("connect failed"));

        var result = await AcerNativeProfiles.SetDetailedAsync(OperatingMode.Turbo, AcerNativeProfiles.OpModeRoute);

        Assert.Equal(new PipeModeResult(false, false), result);
        Assert.Equal("Operating mode was not set (Acer pipe)", Assert.Single(_traces).Title);
    }
}
