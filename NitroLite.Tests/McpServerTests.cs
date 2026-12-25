using System.Text.Json.Nodes;
using NitroLite.Core;
using NitroLite.Core.Mcp;
using NitroLite.Desktop;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The MCP server: the handshake, the tool rules, and the promise that an agent's session ends with the fans back
/// under the firmware's control.
/// </summary>
/// <remarks>
/// No laptop and no pipe: the hardware is a fake, the clock is a lambda, and every assertion reads the JSON-RPC frame
/// the server would have written. The platform half (the adapter over the real backend) is the part these tests cannot
/// cover, which is why the session hands every write through <see cref="IMcpHardware"/> in one place.
/// </remarks>
public class McpServerTests
{
    private static readonly DateTime Noon = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Initialize_AdvertisesTools_AndTheServerName()
    {
        await using var session = new McpServerSession(new FakeHardware());

        var response = Json(response: await session.HandleLineAsync(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}"""));

        Assert.Equal("2025-06-18", response["result"]?["protocolVersion"]?.GetValue<string>());
        Assert.Equal(McpServerSession.ServerName, response["result"]?["serverInfo"]?["name"]?.GetValue<string>());
        Assert.NotNull(response["result"]?["capabilities"]?["tools"]);
        Assert.True(session.IsInitialized);
    }

    [Fact]
    public async Task Initialize_EchoesAnOlderSupportedVersion_AndAnswersAnUnknownOneWithTheNewest()
    {
        await using var session = new McpServerSession(new FakeHardware());

        var older = Json(response: await session.HandleLineAsync(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05"}}"""));
        Assert.Equal("2024-11-05", older["result"]?["protocolVersion"]?.GetValue<string>());

        var unknown = Json(response: await session.HandleLineAsync(
            """{"jsonrpc":"2.0","id":2,"method":"initialize","params":{"protocolVersion":"1999-01-01"}}"""));
        Assert.Equal(McpServerSession.ProtocolVersion, unknown["result"]?["protocolVersion"]?.GetValue<string>());
    }

    [Fact]
    public async Task ANotification_IsNeverAnswered()
    {
        await using var session = new McpServerSession(new FakeHardware());

        Assert.Null(await session.HandleLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""));
        Assert.Null(await session.HandleLineAsync("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":1}}"""));
    }

    [Fact]
    public async Task AMalformedLine_IsAParseError_WithANullId()
    {
        await using var session = new McpServerSession(new FakeHardware());

        var response = Json(response: await session.HandleLineAsync("{not json"));

        Assert.Equal(McpJsonRpc.ParseError, response["error"]?["code"]?.GetValue<int>());
        Assert.Null(response["id"]);
    }

    [Fact]
    public async Task AnUnknownMethod_IsMethodNotFound_AndTheSessionSurvives()
    {
        await using var session = new McpServerSession(new FakeHardware());

        var response = Json(response: await session.HandleLineAsync(
            """{"jsonrpc":"2.0","id":7,"method":"resources/list"}"""));
        Assert.Equal(McpJsonRpc.MethodNotFound, response["error"]?["code"]?.GetValue<int>());

        // The failure was one request, not the session: the next call is answered normally.
        var ping = Json(response: await session.HandleLineAsync("""{"jsonrpc":"2.0","id":8,"method":"ping"}"""));
        Assert.NotNull(ping["result"]);
    }

    [Fact]
    public async Task StringAndNumericIds_AreEchoedUnchanged()
    {
        await using var session = new McpServerSession(new FakeHardware());

        var numeric = Json(response: await session.HandleLineAsync("""{"jsonrpc":"2.0","id":42,"method":"ping"}"""));
        var text = Json(response: await session.HandleLineAsync("""{"jsonrpc":"2.0","id":"abc","method":"ping"}"""));

        Assert.Equal(42, numeric["id"]?.GetValue<int>());
        Assert.Equal("abc", text["id"]?.GetValue<string>());
    }

    [Fact]
    public async Task ToolsList_DescribesSixTools_EachWithAnObjectSchema()
    {
        await using var session = new McpServerSession(new FakeHardware());
        await session.HandleLineAsync(
            """{"jsonrpc":"2.0","id":0,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""");

        var response = Json(response: await session.HandleLineAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""));
        var tools = response["result"]?["tools"]?.AsArray();
        Assert.NotNull(tools);
        Assert.Equal(6, tools!.Count);

        var names = tools.Select(t => t?["name"]?.GetValue<string>()).ToList();
        Assert.Equal(names.Distinct().Count(), names.Count);
        Assert.Contains(McpToolSet.SetModeTool, names);
        Assert.Contains(McpToolSet.SetFanCurveTool, names);

        foreach (var tool in tools)
        {
            Assert.Equal("object", tool?["inputSchema"]?["type"]?.GetValue<string>());
            Assert.False(string.IsNullOrWhiteSpace(tool?["description"]?.GetValue<string>()));
            Assert.False(tool?["inputSchema"]?["properties"]?.AsObject().ContainsKey("required") ?? true,
                "required belongs beside properties, not inside it");
        }

        // The one schema a client reads before its first write: the mode is the only way to call it.
        var setMode = tools.Single(t => t?["name"]?.GetValue<string>() == McpToolSet.SetModeTool);
        Assert.Equal(["mode"], setMode?["inputSchema"]?["required"]?.AsArray().Select(n => n!.GetValue<string>()) ?? []);
        Assert.NotNull(setMode?["inputSchema"]?["properties"]?["mode"]?["enum"]);
    }

    [Fact]
    public async Task AnUnknownTool_IsInvalidParams()
    {
        await using var session = new McpServerSession(new FakeHardware());
        await session.HandleLineAsync(
            """{"jsonrpc":"2.0","id":0,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""");

        var response = Json(response: await session.HandleLineAsync(
            """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"nitrolite_format_disk","arguments":{}}}"""));

        Assert.Equal(McpJsonRpc.InvalidParams, response["error"]?["code"]?.GetValue<int>());
    }

    [Fact]
    public async Task Status_ReportsWhatTheMachineIsSetTo_AndWhatCanBeRestored()
    {
        var hardware = new FakeHardware
        {
            State = new McpState
            {
                Backend = "fake",
                Available = true,
                FanControl = true,
                ModeControl = true,
                SupportedModes = [OperatingMode.Quiet, OperatingMode.Default, OperatingMode.Turbo],
                Mode = OperatingMode.Default,
                Fan = FanMode.Auto,
                CpuTemperatureC = 62,
                GpuTemperatureC = 55,
                CpuFanRpm = 2400,
                GpuFanRpm = 2300
            }
        };

        await using var session = new McpServerSession(hardware);
        var body = await CallTool(session, McpToolSet.StatusTool, new JsonObject());

        Assert.False(body.IsError);
        Assert.Equal("balanced", body.Payload["mode"]?["value"]?.GetValue<string>());
        Assert.True(body.Payload["mode"]?["confirmed"]?.GetValue<bool>());
        Assert.Equal(62, body.Payload["telemetry"]?["cpuTemperatureC"]?.GetValue<double>());
        Assert.Equal("auto", body.Payload["restorable"]?["fanMode"]?.GetValue<string>());
        Assert.Equal("balanced", body.Payload["restorable"]?["mode"]?.GetValue<string>());
    }

    [Fact]
    public async Task ACapabilityTheMachineDoesNotHave_RefusesTheWrite_WithoutTouchingTheHardware()
    {
        var hardware = new FakeHardware
        {
            State = new McpState { Available = true, FanControl = false, ModeControl = true, Mode = OperatingMode.Default }
        };

        await using var session = new McpServerSession(hardware);
        var body = await CallTool(session, McpToolSet.SetFanTool, new JsonObject { ["mode"] = "max" });

        Assert.True(body.IsError);
        Assert.Empty(hardware.FanWrites);
    }

    [Fact]
    public async Task SetMode_OnASentOnlyModel_SaysSent_NotConfirmed()
    {
        var hardware = new FakeHardware
        {
            State = new McpState { Available = true, ModeControl = true, ModeIsSentOnly = true, Mode = OperatingMode.Turbo }
        };

        await using var session = new McpServerSession(hardware);
        var body = await CallTool(session, McpToolSet.SetModeTool, new JsonObject { ["mode"] = "turbo" });

        Assert.False(body.IsError);
        Assert.False(body.Payload["confirmed"]?.GetValue<bool>());
        Assert.Contains("sent", body.Payload["detail"]?.GetValue<string>(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal([OperatingMode.Turbo], hardware.ModeWrites);
    }

    [Theory]
    [InlineData("custom", FanMode.Custom, false, 1)]  // still on the session's speed: written again
    [InlineData("max", FanMode.Max, false, 1)]
    [InlineData("custom", FanMode.Auto, false, 0)]    // someone chose Auto since: never written over
    [InlineData("custom", null, false, 0)]            // unknown is not permission
    [InlineData("custom", FanMode.Custom, true, 0)]   // the window does it itself
    [InlineData("auto", FanMode.Auto, false, 0)]
    public async Task SetMode_WritesTheSessionsFanSettingAgain_OnlyWhileItIsInForce(
        string set, FanMode? reported, bool window, int rewrites)
    {
        // Issue 28: a mode change can put the fans back on Auto.
        var hardware = new FakeHardware();
        await using var session = new McpServerSession(hardware);
        var arguments = new JsonObject { ["mode"] = set };
        if (set == "custom") (arguments["cpuPercent"], arguments["gpuPercent"]) = (60, 70);
        await CallTool(session, McpToolSet.SetFanTool, arguments);
        var first = Assert.Single(hardware.FanWrites);
        hardware.FanWrites.Clear();
        hardware.State = hardware.State with { Fan = reported, WindowOwnsFans = window };

        var body = await CallTool(session, McpToolSet.SetModeTool, new JsonObject { ["mode"] = "turbo" });

        Assert.False(body.IsError);
        Assert.Equal(Enumerable.Repeat(first, rewrites), hardware.FanWrites);
    }

    [Fact]
    public async Task SetMode_AfterARestore_WritesTheRestoredSpeed_NotTheOlderOne()
    {
        var hardware = new FakeHardware();
        await using var session = new McpServerSession(hardware);
        await CallTool(session, McpToolSet.SetFanTool, new JsonObject { ["mode"] = "custom", ["cpuPercent"] = 40 });
        await CallTool(session, McpToolSet.RestoreTool, new JsonObject
        {
            ["snapshot"] = new JsonObject { ["fanMode"] = "custom", ["cpuPercent"] = 80 }
        });
        hardware.FanWrites.Clear();
        hardware.State = hardware.State with { Fan = FanMode.Custom };

        await CallTool(session, McpToolSet.SetModeTool, new JsonObject { ["mode"] = "turbo" });

        Assert.Equal((FanMode.Custom, (int?)80, (int?)80), Assert.Single(hardware.FanWrites));
    }

    [Fact]
    public async Task SetMode_AfterACustomWithNoPercentage_RepeatsThatCall_NotAnOlderNumber()
    {
        var hardware = new FakeHardware();
        await using var session = new McpServerSession(hardware);
        await CallTool(session, McpToolSet.SetFanTool, new JsonObject { ["mode"] = "custom", ["cpuPercent"] = 40 });
        await CallTool(session, McpToolSet.SetFanTool, new JsonObject { ["mode"] = "custom" });
        hardware.FanWrites.Clear();
        hardware.State = hardware.State with { Fan = FanMode.Custom };

        await CallTool(session, McpToolSet.SetModeTool, new JsonObject { ["mode"] = "turbo" });

        Assert.Equal((FanMode.Custom, (int?)null, (int?)null), Assert.Single(hardware.FanWrites));
    }

    [Fact]
    public async Task SetMode_AfterACurveEndedWithARefusedHandBack_DoesNotWriteTheSpeedFromBeforeTheCurve()
    {
        var hardware = new FakeHardware { Temperature = new McpTemperature(70, true) };
        await using var session = new McpServerSession(hardware, TimeSpan.FromHours(1));
        await CallTool(session, McpToolSet.SetFanTool, new JsonObject { ["mode"] = "custom", ["cpuPercent"] = 40 });
        await CallTool(session, McpToolSet.SetFanCurveTool, new JsonObject { ["enabled"] = true });
        hardware.FanResult = (_, _, _) => McpWriteOutcome.Refused("busy");
        await CallTool(session, McpToolSet.SetFanCurveTool, new JsonObject { ["enabled"] = false });
        hardware.FanResult = null;
        hardware.FanWrites.Clear();
        hardware.State = hardware.State with { Fan = FanMode.Custom };

        await CallTool(session, McpToolSet.SetModeTool, new JsonObject { ["mode"] = "turbo" });

        Assert.Empty(hardware.FanWrites);
    }

    [Fact]
    public async Task SetMode_WhileTheCurveRuns_MakesItWriteItsSpeedAgain()
    {
        var hardware = new FakeHardware { Temperature = new McpTemperature(70, true) };
        await using var session = new McpServerSession(hardware, TimeSpan.FromMilliseconds(50), () => Noon);
        await CallTool(session, McpToolSet.SetFanCurveTool, new JsonObject { ["enabled"] = true });

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (hardware.FanWrites.Count < 1 && DateTime.UtcNow < deadline) await Task.Delay(20);
        await Task.Delay(300);
        Assert.Single(hardware.FanWrites); // an unchanged speed is not repeated on its own

        await CallTool(session, McpToolSet.SetModeTool, new JsonObject { ["mode"] = "turbo" });
        while (hardware.FanWrites.Count < 2 && DateTime.UtcNow < deadline) await Task.Delay(20);

        Assert.Equal(2, hardware.FanWrites.Count);
        Assert.Equal(hardware.FanWrites[0], hardware.FanWrites[1]);
    }

    [Fact]
    public async Task TheCurve_AfterAModeChange_WritesItsUnchangedSpeedAgain()
    {
        var hardware = new FakeHardware { Temperature = new McpTemperature(70, true) };
        using var runner = new McpFanCurveRunner(hardware, new FanCurve(null), TimeSpan.FromHours(1), () => Noon);

        Assert.True(await runner.StepOnceAsync());
        Assert.False(await runner.StepOnceAsync());
        runner.ReapplyOnNextStep();
        Assert.True(await runner.StepOnceAsync());
        Assert.False(await runner.StepOnceAsync());

        Assert.Equal(2, hardware.FanWrites.Count);
        Assert.Equal(hardware.FanWrites[0], hardware.FanWrites[1]);
    }

    [Fact]
    public async Task SetMode_OnTheWindowsPowerMode_SaysTheModeIsAWindowsSetting()
    {
        var hardware = new FakeHardware
        {
            State = new McpState { Available = true, ModeControl = true, ModesAreWindowsPowerMode = true, Mode = OperatingMode.Default }
        };

        await using var session = new McpServerSession(hardware);
        var body = await CallTool(session, McpToolSet.SetModeTool, new JsonObject { ["mode"] = "performance" });

        Assert.False(body.IsError);
        Assert.Contains("Windows power mode", body.Payload["detail"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("Best performance", body.Payload["detail"]?.GetValue<string>(), StringComparison.Ordinal);

        // An ordinary model gets no such note.
        var plain = new FakeHardware { State = new McpState { Available = true, ModeControl = true, Mode = OperatingMode.Default } };
        await using var other = new McpServerSession(plain);
        var normal = await CallTool(other, McpToolSet.SetModeTool, new JsonObject { ["mode"] = "performance" });
        Assert.Null(normal.Payload["detail"]);
    }

    [Fact]
    public async Task SetFan_RejectsAPercentageOutsideTheRangeTheServiceAccepts()
    {
        await using var session = new McpServerSession(new FakeHardware());

        var body = await CallTool(session, McpToolSet.SetFanTool,
            new JsonObject { ["mode"] = "custom", ["cpuPercent"] = 5 });

        Assert.True(body.IsError);
    }

    [Fact]
    public async Task SetFan_PassesTheFixedSpeedThrough_AndRemembersItForTheSnapshot()
    {
        var hardware = new FakeHardware();
        await using var session = new McpServerSession(hardware);

        var written = await CallTool(session, McpToolSet.SetFanTool,
            new JsonObject { ["mode"] = "custom", ["cpuPercent"] = 55, ["gpuPercent"] = 50 });
        Assert.False(written.IsError);

        var status = await CallTool(session, McpToolSet.StatusTool, new JsonObject());
        Assert.Equal(55, status.Payload["restorable"]?["cpuPercent"]?.GetValue<int>());
        Assert.Equal("custom", status.Payload["fan"]?["written"]?["mode"]?.GetValue<string>());
        Assert.Single(hardware.FanWrites);
        Assert.Equal((FanMode.Custom, (int?)55, (int?)50), hardware.FanWrites[0]);
    }

    [Fact]
    public async Task Restore_PutsBackTheModeAndTheFan_AndStopsTheCurve()
    {
        var hardware = new FakeHardware();
        await using var session = new McpServerSession(hardware);

        await CallTool(session, McpToolSet.SetFanCurveTool, new JsonObject
        {
            ["enabled"] = true,
            ["points"] = new JsonArray
            {
                new JsonObject { ["temperatureC"] = 50, ["percent"] = 40 },
                new JsonObject { ["temperatureC"] = 90, ["percent"] = 100 }
            }
        });

        var body = await CallTool(session, McpToolSet.RestoreTool, new JsonObject
        {
            ["snapshot"] = new JsonObject
            {
                ["mode"] = "balanced",
                ["fanMode"] = "custom",
                ["cpuPercent"] = 45
            }
        });

        Assert.False(body.IsError);
        Assert.True(body.Payload["curveStopped"]?.GetValue<bool>());
        Assert.Equal([OperatingMode.Default], hardware.ModeWrites);

        // The curve is stopped before the fan is put back, so the hand-back is in the sequence but not the last word:
        // the restore ends with the fixed speed the snapshot was taken with.
        Assert.Contains((FanMode.Auto, (int?)null, (int?)null), hardware.FanWrites);
        Assert.Equal((FanMode.Custom, (int?)45, (int?)45), hardware.FanWrites[^1]);
    }

    [Fact]
    public async Task Restore_RefusesAFixedSpeedOutsideTheRangeTheServiceAccepts()
    {
        // A snapshot is client input. Zero percent is below the service's floor and would be written as-is by a floor
        // that only raises, which is exactly the value the curve's own limit exists to prevent.
        var hardware = new FakeHardware();
        await using var session = new McpServerSession(hardware);

        var body = await CallTool(session, McpToolSet.RestoreTool, new JsonObject
        {
            ["snapshot"] = new JsonObject { ["fanMode"] = "custom", ["cpuPercent"] = 0 }
        });

        Assert.True(body.IsError);
        Assert.DoesNotContain(hardware.FanWrites, w => w.Mode == FanMode.Custom);
    }

    [Fact]
    public async Task Restore_RefusesACustomFanWithNoPercentage_RatherThanGuessingOne()
    {
        var hardware = new FakeHardware();
        await using var session = new McpServerSession(hardware);

        var body = await CallTool(session, McpToolSet.RestoreTool, new JsonObject
        {
            ["snapshot"] = new JsonObject { ["fanMode"] = "custom" }
        });

        Assert.True(body.IsError);
        Assert.DoesNotContain(hardware.FanWrites, w => w.Mode == FanMode.Custom);
    }

    [Fact]
    public async Task Status_OnACustomFanThisSessionDidNotWrite_LeavesTheFanOut_AndRestorePutsTheModeBack()
    {
        // The window owns a fixed or curved fan: this session has no percentage to give back, and a snapshot that names
        // "custom" with none is refused whole, mode included.
        var hardware = new FakeHardware();
        hardware.State = hardware.State with { Fan = FanMode.Custom };
        await using var session = new McpServerSession(hardware);

        var status = await CallTool(session, McpToolSet.StatusTool, new JsonObject());
        var restorable = status.Payload["restorable"]!.AsObject();
        Assert.Null(restorable["fanMode"]);
        Assert.False(string.IsNullOrWhiteSpace(restorable["fanNote"]?.GetValue<string>()));
        Assert.Equal("balanced", restorable["mode"]?.GetValue<string>());

        var body = await CallTool(session, McpToolSet.RestoreTool, new JsonObject { ["snapshot"] = restorable.DeepClone() });

        Assert.False(body.IsError);
        Assert.Equal([OperatingMode.Default], hardware.ModeWrites);
        Assert.DoesNotContain(hardware.FanWrites, w => w.Mode == FanMode.Custom);
    }

    [Fact]
    public async Task DisposingTheSession_HandsTheFansBackToTheFirmware()
    {
        var hardware = new FakeHardware();
        var session = new McpServerSession(hardware, curveInterval: TimeSpan.FromMilliseconds(10));

        await CallTool(session, McpToolSet.SetFanCurveTool, new JsonObject { ["enabled"] = true });

        // The curve must actually have taken the fans over, or "hands them back" is a claim about nothing.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!hardware.FanWrites.Any(w => w.Mode == FanMode.Custom) && DateTime.UtcNow < deadline)
            await Task.Delay(20);

        Assert.Contains(hardware.FanWrites, w => w.Mode == FanMode.Custom);

        await session.DisposeAsync();

        Assert.Equal(FanMode.Auto, hardware.FanWrites[^1].Mode);
    }

    [Fact]
    public async Task ToolsBeforeTheHandshake_AreRefused()
    {
        await using var session = new McpServerSession(new FakeHardware());

        var response = Json(response: await session.HandleLineAsync(
            """{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""));

        Assert.Equal(McpJsonRpc.InvalidRequest, response["error"]?["code"]?.GetValue<int>());
        Assert.Contains("initialize", response["error"]?["message"]?.GetValue<string>() ?? "");
    }

    [Fact]
    public async Task ARequestWithANullId_IsStillAnswered()
    {
        // "id": null is forbidden rather than a notification; a client that sends it is waiting for an answer.
        await using var session = new McpServerSession(new FakeHardware());

        var response = await session.HandleLineAsync("""{"jsonrpc":"2.0","id":null,"method":"ping"}""");

        Assert.NotNull(response);
        var frame = Json(response);
        Assert.Equal("2.0", frame["jsonrpc"]?.GetValue<string>());
        Assert.Null(frame["error"]);
    }

    [Fact]
    public async Task AMessageThatIsNotJsonRpc20_IsRefused()
    {
        await using var session = new McpServerSession(new FakeHardware());

        var wrongVersion = Json(response: await session.HandleLineAsync(
            """{"jsonrpc":"1.0","id":1,"method":"ping"}"""));
        Assert.Equal(McpJsonRpc.InvalidRequest, wrongVersion["error"]?["code"]?.GetValue<int>());

        var missing = Json(response: await session.HandleLineAsync("""{"id":2,"method":"ping"}"""));
        Assert.Equal(McpJsonRpc.InvalidRequest, missing["error"]?["code"]?.GetValue<int>());
    }

    [Fact]
    public async Task SetFan_StopsTheSessionsOwnCurve_SoOneOwnerWritesTheFans()
    {
        var hardware = new FakeHardware();
        await using var session = new McpServerSession(hardware, curveInterval: TimeSpan.FromMinutes(5));

        await CallTool(session, McpToolSet.SetFanCurveTool, new JsonObject { ["enabled"] = true });

        var body = await CallTool(session, McpToolSet.SetFanTool,
            new JsonObject { ["mode"] = "custom", ["cpuPercent"] = 60 });

        Assert.False(body.IsError);
        Assert.True(body.Payload["curveStopped"]?.GetValue<bool>());

        var status = await CallTool(session, McpToolSet.StatusTool, new JsonObject());
        Assert.False(status.Payload["fan"]?["curve"]?["running"]?.GetValue<bool>());

        // Stopping the curve is a hand-back, and it comes before the fixed speed it was replaced by.
        Assert.Equal(FanMode.Custom, hardware.FanWrites[^1].Mode);
        Assert.Contains(hardware.FanWrites, w => w.Mode == FanMode.Auto);
    }

    [Fact]
    public async Task SetFan_WhileTheWindowIsOpen_SaysTheWindowCanOverwriteIt()
    {
        var hardware = new FakeHardware
        {
            State = new McpState
            {
                Available = true,
                FanControl = true,
                ModeControl = true,
                WindowOwnsFans = true,
                Mode = OperatingMode.Default,
                Fan = FanMode.Auto
            }
        };

        await using var session = new McpServerSession(hardware);
        var body = await CallTool(session, McpToolSet.SetFanTool,
            new JsonObject { ["mode"] = "custom", ["cpuPercent"] = 60 });

        // The write is allowed — the window may be idle — but the answer says who else can take the fans back.
        Assert.False(body.IsError);
        Assert.True(body.Payload["windowOwnsFans"]?.GetValue<bool>());
        Assert.Contains("window", body.Payload["detail"]?.GetValue<string>() ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Restore_ChecksTheWholeSnapshot_BeforeItStopsTheCurveOrChangesTheMode()
    {
        // A refused restore must change nothing: the half-restored machine (curve stopped, mode moved, fan refused) is
        // the state this ordering exists to prevent.
        var hardware = new FakeHardware();
        await using var session = new McpServerSession(hardware, curveInterval: TimeSpan.FromMinutes(5));

        await CallTool(session, McpToolSet.SetFanCurveTool, new JsonObject { ["enabled"] = true });

        var body = await CallTool(session, McpToolSet.RestoreTool, new JsonObject
        {
            ["snapshot"] = new JsonObject { ["mode"] = "turbo", ["fanMode"] = "custom", ["cpuPercent"] = 5 }
        });

        Assert.True(body.IsError);
        Assert.Empty(hardware.ModeWrites);
        Assert.Empty(hardware.FanWrites);

        var status = await CallTool(session, McpToolSet.StatusTool, new JsonObject());
        Assert.True(status.Payload["fan"]?["curve"]?["running"]?.GetValue<bool>());
    }

    [Fact]
    public async Task SetFanAuto_DoesNotTrustARefusedHandBack()
    {
        // The curve's stop is a write like any other, and it can be refused. Answering "the fans are back" then would
        // leave a fixed speed in the firmware while the agent believes it is on automatic.
        var hardware = new FakeHardware
        {
            Temperature = new McpTemperature(75, true),
            FanResult = (mode, _, _) => mode == FanMode.Auto
                ? McpWriteOutcome.Refused("the firmware ignored the hand-back")
                : McpWriteOutcome.Success()
        };

        await using var session = new McpServerSession(hardware, curveInterval: TimeSpan.FromMinutes(5));
        await CallTool(session, McpToolSet.SetFanCurveTool, new JsonObject { ["enabled"] = true });

        var attempts = hardware.FanWrites.Count(w => w.Mode == FanMode.Auto);
        var body = await CallTool(session, McpToolSet.SetFanTool, new JsonObject { ["mode"] = "auto" });

        Assert.True(body.IsError);
        Assert.False(body.Payload["fansHandedBack"]?.GetValue<bool>() ?? true);

        // The request was tried again on its own account instead of being answered from the refused hand-back.
        Assert.True(hardware.FanWrites.Count(w => w.Mode == FanMode.Auto) > attempts);
    }

    [Fact]
    public async Task ACurveIsRefused_WhileTheWindowOwnsTheFans()
    {
        var hardware = new FakeHardware
        {
            State = new McpState
            {
                Available = true,
                FanControl = true,
                ModeControl = true,
                WindowOwnsFans = true,
                Mode = OperatingMode.Default,
                Fan = FanMode.Auto
            }
        };

        await using var session = new McpServerSession(hardware);
        var body = await CallTool(session, McpToolSet.SetFanCurveTool, new JsonObject { ["enabled"] = true });

        Assert.True(body.IsError);
        Assert.Empty(hardware.FanWrites);
    }

    [Fact]
    public async Task StoppingWithACancelledToken_StillHandsTheFansBack()
    {
        // Ctrl+C during a restore is exactly this: a token that is already cancelled. A hand-back linked to it would be
        // born cancelled and never reach the firmware, leaving a fixed speed behind after the app has closed.
        var hardware = new FakeHardware { Temperature = new McpTemperature(70, true) };
        var runner = new McpFanCurveRunner(hardware, new FanCurve(null), TimeSpan.FromMilliseconds(10), () => Noon);

        await runner.StepOnceAsync();
        Assert.Equal(FanMode.Custom, hardware.FanWrites[^1].Mode);

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await runner.StopAsync(cancellationToken: cancelled.Token);

        Assert.Equal(FanMode.Auto, hardware.FanWrites[^1].Mode);
        runner.Dispose();
    }

    [Fact]
    public async Task AStopThatOutlivesAStuckWrite_StillLeavesTheFansOnAuto()
    {
        // A Custom write stuck in the backend for longer than the stop waits lands after the hand-back gave up. Nothing
        // would own that fixed speed any more, so the step that finished it gives the fans back itself.
        var hardware = new StuckWriteHardware();
        var runner = new McpFanCurveRunner(hardware, new FanCurve(null), TimeSpan.FromMilliseconds(10), () => Noon,
            stopTimeout: TimeSpan.FromMilliseconds(50));
        runner.Start();
        await hardware.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(await runner.StopAsync(handBackIsFinal: true));

        hardware.Release.SetResult();
        await WaitUntilAsync(() => hardware.Landed.Any(w => w.Mode == FanMode.Auto));

        Assert.Equal(FanMode.Auto, hardware.Landed[^1].Mode);
        runner.Dispose();
    }

    [Fact]
    public async Task ANewerFanWrite_IsNotOverriddenByAnAutoFromAStopThatWasNotFinal()
    {
        // set_fan max stops the curve first and writes after it. A late Custom write from the stopped curve must not
        // answer that with an Auto of its own: the newer request is the one the caller asked for.
        var hardware = new StuckWriteHardware();
        var runner = new McpFanCurveRunner(hardware, new FanCurve(null), TimeSpan.FromMilliseconds(10), () => Noon,
            stopTimeout: TimeSpan.FromMilliseconds(50));
        runner.Start();
        await hardware.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(await runner.StopAsync());
        await hardware.SetFanAsync(FanMode.Max, null, null, CancellationToken.None);

        hardware.Release.SetResult();
        await WaitUntilAsync(() => hardware.Landed.Count(w => w.Mode == FanMode.Custom) == 1);
        await Task.Delay(300);

        // Only the write that was already in flight when the stop gave up may land late; the curve adds nothing of its
        // own after it (no second Custom, no Auto over the Max).
        var landed = hardware.Landed;
        Assert.Equal([FanMode.Max, FanMode.Custom], landed.Select(w => w.Mode));
        runner.Dispose();
    }

    [Fact]
    public async Task DisposingARunnerWhoseStepIsStillInTheBackend_StillEndsOnAuto()
    {
        var hardware = new StuckWriteHardware();
        var runner = new McpFanCurveRunner(hardware, new FanCurve(null), TimeSpan.FromMilliseconds(10), () => Noon,
            stopTimeout: TimeSpan.FromMilliseconds(50));
        runner.Start();
        await hardware.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        runner.Dispose();
        hardware.Release.SetResult();

        // The step finishes after the dispose gave up waiting: it still gives the fans back, and it still has a gate to
        // release (the dispose did not take it away from under the step).
        await WaitUntilAsync(() => hardware.Landed.Any(w => w.Mode == FanMode.Auto));
        Assert.Equal(FanMode.Auto, hardware.Landed[^1].Mode);

        // A gate disposed under the step would show up as the step's own failure.
        await Task.Delay(150);
        Assert.DoesNotContain("disposed", runner.LastError ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AReadThatOutlivesANonFinalStop_WritesNothingOverTheNewerFanWrite()
    {
        // The curve's step is stuck reading the die when set_fan max stops it. The read comes back after the Max was
        // written: the step belongs to a curve that has ended, so it must not send its Custom speed over the Max.
        var hardware = new StuckWriteHardware();
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hardware.ReadWaitsFor = read.Task;
        var runner = new McpFanCurveRunner(hardware, new FanCurve(null), TimeSpan.FromMilliseconds(10), () => Noon,
            stopTimeout: TimeSpan.FromMilliseconds(50));
        runner.Start();
        await hardware.ReadEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(await runner.StopAsync());
        await hardware.SetFanAsync(FanMode.Max, null, null, CancellationToken.None);

        // The write side is open, so a Custom the stopped step still sent would land at once and show up below.
        hardware.Release.SetResult();
        read.SetResult();
        await Task.Delay(300);

        Assert.Equal([FanMode.Max], hardware.Landed.Select(w => w.Mode));
        runner.Dispose();
    }

    [Fact]
    public async Task AReadThatOutlivesAFinalStop_StillLeavesTheFansOnAuto()
    {
        var hardware = new StuckWriteHardware();
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hardware.ReadWaitsFor = read.Task;
        var runner = new McpFanCurveRunner(hardware, new FanCurve(null), TimeSpan.FromMilliseconds(10), () => Noon,
            stopTimeout: TimeSpan.FromMilliseconds(50));
        runner.Start();
        await hardware.ReadEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(await runner.StopAsync(handBackIsFinal: true));
        read.SetResult();

        await WaitUntilAsync(() => hardware.Landed.Any(w => w.Mode == FanMode.Auto));
        Assert.DoesNotContain(hardware.Landed, w => w.Mode == FanMode.Custom);
        runner.Dispose();
    }

    [Fact]
    public async Task SetFanAuto_WithAWriteStuckPastTheStop_StillEndsOnAuto()
    {
        var hardware = new StuckWriteHardware();
        var tools = new McpToolSet(hardware, TimeSpan.FromMilliseconds(10), () => Noon)
        {
            CurveStopTimeout = TimeSpan.FromMilliseconds(50)
        };
        await using var session = new McpServerSession(tools);

        await CallTool(session, McpToolSet.SetFanCurveTool, new JsonObject { ["enabled"] = true });
        await hardware.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var auto = await CallTool(session, McpToolSet.SetFanTool, new JsonObject { ["mode"] = "auto" });
        Assert.False(auto.IsError);

        hardware.Release.SetResult();
        await WaitUntilAsync(() => hardware.Landed.Any(w => w.Mode == FanMode.Custom));
        await Task.Delay(300);

        Assert.Equal(FanMode.Auto, hardware.Landed[^1].Mode);
    }

    [Fact]
    public async Task Restore_WithNoFanPart_WithAWriteStuckPastTheStop_StillEndsOnAuto()
    {
        await AssertFinalStopEndsOnAutoAsync(session => CallTool(session, McpToolSet.RestoreTool, new JsonObject
        {
            ["snapshot"] = new JsonObject { ["mode"] = "balanced" }
        }));
    }

    [Fact]
    public async Task Restore_ToAuto_WithAWriteStuckPastTheStop_StillEndsOnAuto()
    {
        await AssertFinalStopEndsOnAutoAsync(session => CallTool(session, McpToolSet.RestoreTool, new JsonObject
        {
            ["snapshot"] = new JsonObject { ["fanMode"] = "auto" }
        }));
    }

    [Fact]
    public async Task SetFanCurveOff_WithAWriteStuckPastTheStop_StillEndsOnAuto()
    {
        await AssertFinalStopEndsOnAutoAsync(session => CallTool(session, McpToolSet.SetFanCurveTool,
            new JsonObject { ["enabled"] = false }));
    }

    [Fact]
    public async Task EndingTheSession_WithAWriteStuckPastTheStop_StillEndsOnAuto()
    {
        await AssertFinalStopEndsOnAutoAsync(async session => await session.DisposeAsync());
    }

    /// <summary>
    /// Starts a curve whose first Custom write sticks, ends it with <paramref name="finalStop"/> (a stop that owes the
    /// fans a last Auto), then lets the stuck write land: the write that lands last must be an Auto.
    /// </summary>
    private static async Task AssertFinalStopEndsOnAutoAsync(Func<McpServerSession, Task> finalStop)
    {
        var hardware = new StuckWriteHardware();
        var tools = new McpToolSet(hardware, TimeSpan.FromMilliseconds(10), () => Noon)
        {
            CurveStopTimeout = TimeSpan.FromMilliseconds(50)
        };
        await using var session = new McpServerSession(tools);

        await CallTool(session, McpToolSet.SetFanCurveTool, new JsonObject { ["enabled"] = true });
        await hardware.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await finalStop(session);

        hardware.Release.SetResult();
        await WaitUntilAsync(() => hardware.Landed.Any(w => w.Mode == FanMode.Custom));
        await Task.Delay(300);

        Assert.Equal(FanMode.Auto, hardware.Landed[^1].Mode);
    }

    [Fact]
    public async Task SetFanMax_WithAWriteStuckPastTheStop_DoesNotGetAnAutoOverIt()
    {
        var hardware = new StuckWriteHardware();
        var tools = new McpToolSet(hardware, TimeSpan.FromMilliseconds(10), () => Noon)
        {
            CurveStopTimeout = TimeSpan.FromMilliseconds(50)
        };
        await using var session = new McpServerSession(tools);

        await CallTool(session, McpToolSet.SetFanCurveTool, new JsonObject { ["enabled"] = true });
        await hardware.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await CallTool(session, McpToolSet.SetFanTool, new JsonObject { ["mode"] = "max" });

        hardware.Release.SetResult();
        await WaitUntilAsync(() => hardware.Landed.Any(w => w.Mode == FanMode.Custom));
        await Task.Delay(300);

        var landed = hardware.Landed;
        Assert.DoesNotContain(landed.Skip(landed.FindIndex(w => w.Mode == FanMode.Max)), w => w.Mode == FanMode.Auto);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(10);
        Assert.True(condition(), "the condition was not reached in time");
    }

    /// <summary>A backend whose first Custom write waits for the test, ignoring the token, as a stuck WMI call does.</summary>
    private sealed class StuckWriteHardware : IMcpHardware
    {
        private int _blocked;

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReadEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>When set, the first temperature read waits for this task, ignoring the token.</summary>
        public Task? ReadWaitsFor { get; set; }

        private int _readBlocked;

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Fan writes in the order they reached the firmware (a stuck one lands when it is released).</summary>
        public List<(FanMode Mode, int? CpuPercent, int? GpuPercent)> Landed
        {
            get
            {
                lock (_landed) return _landed.ToList();
            }
        }

        private readonly List<(FanMode Mode, int? CpuPercent, int? GpuPercent)> _landed = new();

        public Task<McpState> ReadStateAsync(CancellationToken cancellationToken) => Task.FromResult(new McpState
        {
            Backend = "fake", Available = true, FanControl = true, ModeControl = true, Fan = FanMode.Auto
        });

        public Task<McpWriteOutcome> SetModeAsync(OperatingMode mode, CancellationToken cancellationToken) =>
            Task.FromResult(McpWriteOutcome.Success());

        public async Task<McpWriteOutcome> SetFanAsync(FanMode mode, int? cpuPercent, int? gpuPercent,
            CancellationToken cancellationToken)
        {
            if (mode == FanMode.Custom && Interlocked.Exchange(ref _blocked, 1) == 0)
            {
                Entered.TrySetResult();
                await Release.Task.ConfigureAwait(false);
            }

            lock (_landed) _landed.Add((mode, cpuPercent, gpuPercent));
            return McpWriteOutcome.Success();
        }

        public async Task<McpTemperature> ReadCpuTemperatureAsync(CancellationToken cancellationToken)
        {
            if (ReadWaitsFor != null && Interlocked.Exchange(ref _readBlocked, 1) == 0)
            {
                ReadEntered.TrySetResult();
                await ReadWaitsFor.ConfigureAwait(false);
            }

            return new McpTemperature(70, true);
        }
    }

    [Fact]
    public async Task TheCurve_WritesOnlyWhenTheTargetChanges_AndFollowsTheCurveShape()
    {
        var hardware = new FakeHardware { Temperature = new McpTemperature(50, true) };
        var runner = new McpFanCurveRunner(hardware, new FanCurve(new[]
        {
            new FanCurvePoint(40, 30),
            new FanCurvePoint(90, 100)
        }), TimeSpan.FromMilliseconds(10), () => Noon);

        Assert.True(await runner.StepOnceAsync());
        Assert.Equal(FanMode.Custom, hardware.FanWrites[^1].Mode);
        int first = hardware.FanWrites[^1].CpuPercent!.Value;

        // Same temperature, same target: the evaluator proposes nothing, so nothing is written.
        int writes = hardware.FanWrites.Count;
        Assert.False(await runner.StepOnceAsync());
        Assert.Equal(writes, hardware.FanWrites.Count);

        // Rising is immediate, and the curve's safety floor applies above 90 C whatever the shape says.
        hardware.Temperature = new McpTemperature(96, true);
        Assert.True(await runner.StepOnceAsync());
        Assert.Equal(100, hardware.FanWrites[^1].CpuPercent);
        Assert.True(first < 100);

        await runner.StopAsync();
        Assert.Equal(FanMode.Auto, hardware.FanWrites[^1].Mode);
        runner.Dispose();
    }

    [Fact]
    public async Task TheCurve_HandsTheFansBackOnce_WhenTheDieReadingIsLost()
    {
        var hardware = new FakeHardware { Temperature = McpTemperature.Missing };
        var runner = new McpFanCurveRunner(hardware, new FanCurve(null), TimeSpan.FromMilliseconds(10), () => Noon);

        Assert.False(await runner.StepOnceAsync());
        Assert.False(await runner.StepOnceAsync());

        // One hand-back, not one per tick: nothing else would ever change the fans, so repeating it would be noise.
        Assert.Single(hardware.FanWrites);
        Assert.Equal(FanMode.Auto, hardware.FanWrites[0].Mode);

        runner.Dispose();
    }

    [Fact]
    public async Task TheCurve_StopsAfterRepeatedRefusals_AndLeavesTheFansToTheFirmware()
    {
        var hardware = new FakeHardware
        {
            Temperature = new McpTemperature(70, true),
            FanResult = (_, _, _) => McpWriteOutcome.Refused("the firmware ignored the write")
        };

        var runner = new McpFanCurveRunner(hardware, new FanCurve(null), TimeSpan.FromMilliseconds(10), () => Noon);
        runner.Start();

        var deadline = DateTime.UtcNow.AddSeconds(10);
        // The runner reads as stopped a moment before its last write, so that write is waited for as well.
        while ((runner.IsRunning || hardware.LastFanWrite != FanMode.Auto) && DateTime.UtcNow < deadline) await Task.Delay(20);

        Assert.False(runner.IsRunning);
        Assert.Contains("refused", runner.LastError ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Equal(FanMode.Auto, hardware.FanWrites[^1].Mode);
        runner.Dispose();
    }

    [Fact]
    public void TheNetworkListener_IsOffByDefault_AndTheFlagsAreKnown()
    {
        Assert.False(new AppSettings().McpNetworkEnabled);

        // A flag nothing reads opens the window when a command was meant, so the new spellings are in both lists.
        Assert.Contains("--mcp", CliTaskRunner.KnownFlags);
        Assert.Contains("--mcp-listen", CliTaskRunner.KnownFlags);
        Assert.Contains("--mcp-port", CliTaskRunner.KnownFlags);
        Assert.True(SingleInstanceGuard.IsNonWindowCommandLine("\"NitroLite.Desktop.exe\" --mcp"));
        Assert.True(SingleInstanceGuard.IsNonWindowCommandLine("\"NitroLite.Desktop.exe\" --mcp-listen --mcp-port 9000"));
    }

    [Fact]
    public void TheListener_OnlyAcceptsAnInitializeCarryingTheToken()
    {
        const string token = "the-real-token";

        Assert.True(McpHost.Authorizes(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"auth":{"token":"the-real-token"}}}""", token));

        Assert.False(McpHost.Authorizes(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"auth":{"token":"wrong"}}}""", token));

        // Anything before the handshake, and a handshake with no token at all, are both refused.
        Assert.False(McpHost.Authorizes(
            """{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{"auth":{"token":"the-real-token"}}}""", token));
        Assert.False(McpHost.Authorizes(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""", token));
        Assert.False(McpHost.Authorizes("not json", token));
        Assert.False(McpHost.Authorizes(string.Empty, token));

        // A duplicate key throws on the first property read, not at Parse: it must be a refusal, not a dead listener.
        Assert.False(McpHost.Authorizes(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","method":"initialize","params":{"auth":{"token":"the-real-token"}}}""", token));
    }

    [Fact]
    public async Task ADuplicateKey_IsAnError_AndTheSessionSurvives()
    {
        await using var session = new McpServerSession(new FakeHardware());

        var response = Json(response: await session.HandleLineAsync(
            """{"jsonrpc":"2.0","id":1,"id":2,"method":"ping"}"""));
        Assert.Equal(McpJsonRpc.InvalidRequest, response["error"]?["code"]?.GetValue<int>());
        Assert.Null(response["id"]);

        var ping = Json(response: await session.HandleLineAsync("""{"jsonrpc":"2.0","id":3,"method":"ping"}"""));
        Assert.NotNull(ping["result"]);
    }

    private static async Task<(bool IsError, JsonObject Payload)> CallTool(
        McpServerSession session, string tool, JsonObject arguments)
    {
        // Every tool call comes after a handshake, because the server refuses to act on the machine before one.
        await session.HandleLineAsync(
            """{"jsonrpc":"2.0","id":0,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""");

        var request = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 1,
            ["method"] = "tools/call",
            ["params"] = new JsonObject
            {
                ["name"] = tool,
                ["arguments"] = arguments
            }
        };

        var frame = Json(response: await session.HandleLineAsync(request.ToJsonString()));
        Assert.Null(frame["error"]);

        var result = frame["result"]!.AsObject();
        bool isError = result["isError"]?.GetValue<bool>() ?? false;
        var text = result["content"]!.AsArray()[0]!["text"]!.GetValue<string>();

        // A refusal is a sentence, not a document: the tool answers with text when it has nothing structured to say.
        JsonObject? payload = null;
        try
        {
            payload = JsonNode.Parse(text) as JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            // Left null on purpose; the caller asserts on the sentence through the "text" entry.
        }

        return (isError, payload ?? new JsonObject { ["text"] = text });
    }

    private static JsonObject Json(string? response)
    {
        Assert.False(string.IsNullOrWhiteSpace(response), "the server answered nothing");
        return JsonNode.Parse(response!)!.AsObject();
    }

    private sealed class FakeHardware : IMcpHardware
    {
        public McpState State { get; set; } = new()
        {
            Backend = "fake",
            Available = true,
            FanControl = true,
            ModeControl = true,
            SupportedModes = [OperatingMode.Quiet, OperatingMode.Default, OperatingMode.Turbo],
            Mode = OperatingMode.Default,
            Fan = FanMode.Auto,
            CpuTemperatureC = 60
        };

        public McpTemperature Temperature { get; set; } = new(60, true);

        public List<OperatingMode> ModeWrites { get; } = new();

        public List<(FanMode Mode, int? CpuPercent, int? GpuPercent)> FanWrites { get; } = new();

        private volatile object? _lastFanWrite;

        /// <summary>The mode of the newest fan write; safe to read while a runner is still writing.</summary>
        public FanMode? LastFanWrite => (FanMode?)_lastFanWrite;

        public Func<OperatingMode, McpWriteOutcome>? ModeResult { get; set; }

        public Func<FanMode, int?, int?, McpWriteOutcome>? FanResult { get; set; }

        public Task<McpState> ReadStateAsync(CancellationToken cancellationToken) => Task.FromResult(State);

        public Task<McpWriteOutcome> SetModeAsync(OperatingMode mode, CancellationToken cancellationToken)
        {
            ModeWrites.Add(mode);
            return Task.FromResult(ModeResult?.Invoke(mode) ?? McpWriteOutcome.Success(!State.ModeIsSentOnly));
        }

        public Task<McpWriteOutcome> SetFanAsync(FanMode mode, int? cpuPercent, int? gpuPercent,
            CancellationToken cancellationToken)
        {
            FanWrites.Add((mode, cpuPercent, gpuPercent));
            _lastFanWrite = mode;
            return Task.FromResult(FanResult?.Invoke(mode, cpuPercent, gpuPercent) ?? McpWriteOutcome.Success());
        }

        public Task<McpTemperature> ReadCpuTemperatureAsync(CancellationToken cancellationToken) =>
            Task.FromResult(Temperature);
    }
}
