using System.IO;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Wmi;
using Xunit;

namespace NitroLite.Tests;

/// <summary>The wording of the Acer native-profile log lines (issue 3). No pipe is touched.</summary>
public class NativeProfileLogTests
{
    [Fact]
    public void Success_IsOneLine_WithEveryStep()
    {
        var trace = new NativeProfileLog.SetTrace(OperatingMode.Turbo, "pipe");
        trace.Step("pre-read " + NativeProfileLog.DescribeRead(NativeReply.Ok(0x0100), OperatingMode.Default));
        trace.Step("set reply " + NativeProfileLog.DescribeSet(NativeReply.Ok(0)));
        trace.Step("read-back 1/3 " + NativeProfileLog.DescribeRead(NativeReply.Ok(0x0500), OperatingMode.Turbo));
        trace.Succeeded = true;

        Assert.Contains("Operating mode set", trace.Title);
        Assert.DoesNotContain('\n', trace.Detail);
        Assert.Contains("target Turbo", trace.Detail);
        Assert.Contains("set reply 0 (ok)", trace.Detail);
        Assert.Contains("read-back 1/3 raw 0x500 = Turbo", trace.Detail);
        Assert.EndsWith("result: mode read-back matched.", trace.Detail);
    }

    [Fact]
    public void PreReadAlreadyOnTheTarget_ReadBackIsNotCountedAsProof()
    {
        // AN16-61 (issue 3): the service already said Turbo before the write, so a Turbo read-back says nothing.
        var trace = new NativeProfileLog.SetTrace(OperatingMode.Turbo, "OPMODE route") { PreReadMode = OperatingMode.Turbo };
        trace.Step("pre-read " + NativeProfileLog.DescribeRead(NativeReply.Ok(0x0500), OperatingMode.Turbo));
        trace.Step("set reply " + NativeProfileLog.DescribeSet(NativeReply.Ok(0)));
        trace.Step("read-back 1/3 " + NativeProfileLog.DescribeRead(NativeReply.Ok(0x0500), OperatingMode.Turbo));
        trace.Succeeded = true;

        Assert.Contains("already reported Turbo before the write", trace.Detail);
        Assert.Contains("does not prove the change", trace.Detail);
        Assert.DoesNotContain("mode read-back matched", trace.Detail);
        Assert.DoesNotContain('\n', trace.Detail);
        Assert.DoesNotContain("Operating mode set", trace.Title);
    }

    [Fact]
    public void PreReadOnAnotherMode_ReadBackStillCountsAsProof()
    {
        var trace = new NativeProfileLog.SetTrace(OperatingMode.Turbo, "OPMODE route") { PreReadMode = OperatingMode.Default };
        trace.Step("read-back 1/3 " + NativeProfileLog.DescribeRead(NativeReply.Ok(0x0500), OperatingMode.Turbo));
        trace.Succeeded = true;

        Assert.EndsWith("result: mode read-back matched.", trace.Detail);
        Assert.DoesNotContain("does not prove", trace.Detail);
        Assert.Contains("Operating mode set", trace.Title);
    }

    [Fact]
    public void ConnectFailure_NamesStageAndExceptionType()
    {
        var text = NativeProfileLog.DescribeException("connect", new IOException("pipe is busy"));
        Assert.Equal("connect failed: IOException: pipe is busy", text);
        Assert.Contains("refused", NativeProfileLog.DescribeException("connect", new UnauthorizedAccessException("denied")));
        Assert.Contains("timed out", NativeProfileLog.DescribeException("connect", new TimeoutException("x")));
        Assert.Contains("no answer within 1 s", NativeProfileLog.DescribeException("read", new OperationCanceledException()));

        var trace = new NativeProfileLog.SetTrace(OperatingMode.Eco, "pipe");
        trace.Step("pre-read " + NativeProfileLog.DescribeRead(NativeReply.Fail(text), null));
        Assert.Contains("not set", trace.Title);
        Assert.Contains("no answer (connect failed: IOException", trace.Detail);
        Assert.EndsWith("result: NOT applied.", trace.Detail);
    }

    [Fact]
    public void UnexpectedHeader_ReportsHeaderLengthAndRawHex()
    {
        byte[] reply = [0x02, 0x08, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8];
        var text = NativeProfileLog.DescribeBadHeader(reply, 8);
        Assert.NotNull(text);
        Assert.Contains("0x02", text);
        Assert.Contains("length field 8", text);
        Assert.Contains("02 08 00 00 00 01 02 03", text);

        byte[] good = [0x01, 0x08, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0];
        Assert.Null(NativeProfileLog.DescribeBadHeader(good, 8));
    }

    [Fact]
    public void ReadBackMismatch_ShowsEveryAttempt()
    {
        var trace = new NativeProfileLog.SetTrace(OperatingMode.Turbo, "agent gave no mode, fell back to pipe");
        trace.Step("set reply " + NativeProfileLog.DescribeSet(NativeReply.Ok(0)));
        for (int i = 1; i <= 3; i++)
            trace.Step($"read-back {i}/3 " + NativeProfileLog.DescribeRead(NativeReply.Ok(0x0100), OperatingMode.Default));

        Assert.Contains("read-back 1/3 raw 0x100 = Default", trace.Detail);
        Assert.Contains("read-back 3/3 raw 0x100 = Default", trace.Detail);
        Assert.Contains("route agent gave no mode", trace.Detail);
        Assert.EndsWith("result: NOT applied.", trace.Detail);
        Assert.Contains("refused", NativeProfileLog.DescribeSet(NativeReply.Ok(1)));
    }

    [Fact]
    public void AgentDetail_SaysAppliedOnlyWhenReadBackMatches()
    {
        var applied = NativeProfileLog.AgentDetail(OperatingMode.Eco, true, OperatingMode.Eco);
        Assert.EndsWith("result: mode read-back matched.", applied);
        Assert.DoesNotContain("NOT", applied);
        Assert.EndsWith("NOT applied.", NativeProfileLog.AgentDetail(OperatingMode.Eco, true, OperatingMode.Default));
        Assert.Contains("read-back skipped", NativeProfileLog.AgentDetail(OperatingMode.Eco, false, null));
        Assert.Contains("read-back no answer", NativeProfileLog.AgentDetail(OperatingMode.Eco, true, null));
    }

    [Fact]
    public void RepeatedReadFailure_IsLoggedOnce_UntilItChanges()
    {
        var gate = new NativeProfileLog.RepeatGate();
        Assert.True(gate.ShouldLog("connect failed: IOException"));
        Assert.False(gate.ShouldLog("connect failed: IOException"));
        Assert.False(gate.ShouldLog("connect failed: IOException"));
        Assert.True(gate.ShouldLog("unexpected reply header"));
        Assert.False(gate.ShouldLog(null));
        Assert.True(gate.ShouldLog("unexpected reply header"));
    }
}
