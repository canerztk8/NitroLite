using NitroLite.Core.Hardware.Wmi;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// Issue #26: an AN515-58 on BIOS 2.21 answers <c>GetFunction(0x88401)</c> with <c>0x6400080000</c>. The dedicated
/// switch carries the keyboard brightness in byte 4, so the reply has to be read and written back with it.
/// Nothing here touches the hardware: the selector reads are delegates.
/// </summary>
public class Issue26BacklightTimeoutTests
{
    [Theory]
    [InlineData(0x6400080000UL, 100, false)]
    [InlineData(0x1E6400080000UL, 100, true)]
    [InlineData(0x3200080000UL, 50, false)]
    [InlineData(0x1E3200080000UL, 50, true)]
    [InlineData(0x80000UL, 0, false)]
    [InlineData(0x1E0000080000UL, 0, true)]
    public void DedicatedReply_IsReadWithItsBrightnessAndState(ulong reply, int brightness, bool enabled)
    {
        var answers = new List<string>();

        var state = AcerWmiExecutor.ReadTimeout(input =>
        {
            Assert.Equal(0x88401UL, input);
            return reply;
        }, answers);

        Assert.NotNull(state);
        Assert.Equal(0x84, state.Selector);
        Assert.Equal(brightness, state.Brightness);
        Assert.Equal(enabled, state.Enabled);
        Assert.Equal(reply, state.Raw);
        Assert.Empty(answers);
    }

    [Theory]
    [InlineData(true, 0x1E6400088402UL)]
    [InlineData(false, 0x6400088402UL)]
    public void WritingBack_KeepsTheBrightnessThatWasRead(bool enable, ulong payload)
    {
        var state = AcerWmiExecutor.ReadTimeout(_ => 0x6400080000UL);

        Assert.NotNull(state);
        Assert.Equal(payload, AcerWmiProtocol.EncodeBacklightTimeoutSet(state.Selector, state.Brightness, enable));
    }

    [Theory]
    [InlineData(0x6500080000UL)]     // brightness 101
    [InlineData(0x1D6400080000UL)]   // unknown timeout value
    [InlineData(0x0100006400080000UL)] // byte 7 set
    [InlineData(0x01006400080000UL)] // byte 6 set
    [InlineData(0x016400080000UL)]   // timeout of 1 second
    [InlineData(0x6400080001UL)]     // byte 0 (status) set
    [InlineData(0x6400080100UL)]     // byte 1 set
    [InlineData(0x6401080000UL)]     // byte 3 set
    [InlineData(0x6400000000UL)]     // 0x08 flag missing
    [InlineData(0x6400180000UL)]     // extra bit beside the flag
    public void UnrecognisedDedicatedReply_FallsBackToTheCombinedSelector_AndIsRecorded(ulong reply)
    {
        var answers = new List<string>();

        var state = AcerWmiExecutor.ReadTimeout(input => input == 0x88401UL ? reply : 50UL << 32, answers);

        Assert.NotNull(state);
        Assert.Equal(0, state.Selector);
        Assert.Equal(50, state.Brightness);
        Assert.Equal(new[] { $"GetFunction(0x88401) -> 0x{reply:X}" }, answers);
    }
}
