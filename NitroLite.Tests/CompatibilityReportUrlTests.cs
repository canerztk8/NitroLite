using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Wmi;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The "report this laptop on GitHub" link: a title from public model strings, a body from the sanitised report, and a
/// hard length cap because a URL is not a file.
/// </summary>
/// <remarks>
/// The link exists so that a compatibility report arrives without the owner having to know what to paste where. That
/// makes two things load-bearing. The encoding has to survive the trip — the report is full of <c>°</c>, <c>|</c>,
/// newlines and <c>&amp;</c>, and one unescaped ampersand would cut the body at the first table row. And the cap has to
/// be enforced here rather than by the browser, because every browser cuts at a different point and some cut silently,
/// which would leave half a report in a public issue and no sign that anything was lost.
/// </remarks>
public class CompatibilityReportUrlTests
{
    private const string SmallReport =
        "### NitroLite hardware report\n\n| Device | |\n| --- | --- |\n| Model | Nitro AN16-61 |\n"
        + "| BIOS | INSYDE Corp. 1.53 |\n\n| Sensors | |\n| --- | --- |\n| Runtime verification | runtime-verified (2 samples) |\n";

    [Fact]
    public void TheBaseIsTheRepositorysNewIssueForm()
    {
        Assert.Equal("https://github.com/canerztk8/NitroLite/issues/new", CompatibilityReportUrl.NewIssueUrl);
        Assert.Equal(CompatibilityReportUrl.NewIssueUrl, UpdateService.NewIssueUrl);
    }

    [Theory]
    [InlineData("AN16-61", "EV9_SKF", "[Compatibility] AN16-61 (EV9_SKF)")]
    [InlineData("AN16-61", null, "[Compatibility] AN16-61")]
    [InlineData("AN16-61", "", "[Compatibility] AN16-61")]
    [InlineData("", "EV9_SKF", "[Compatibility] (EV9_SKF)")]
    [InlineData(null, null, "[Compatibility]")]
    [InlineData("  AN16-61  ", "  EV9_SKF  ", "[Compatibility] AN16-61 (EV9_SKF)")]
    public void TheTitleNamesTheModelAndTheBoard(string? model, string? board, string expected) =>
        Assert.Equal(expected, CompatibilityReportUrl.BuildTitle(model, board));

    [Fact]
    public void AnAbsurdlyLongTitleIsCutRatherThanRefused()
    {
        var title = CompatibilityReportUrl.BuildTitle(new string('M', 400), new string('B', 400));

        Assert.True(title.Length <= CompatibilityReportUrl.MaximumTitleLength);
        Assert.StartsWith("[Compatibility] MMM", title);
    }

    [Fact]
    public void TheUrlCarriesTheTitleAndTheReport()
    {
        var url = CompatibilityReportUrl.Build("AN16-61", "EV9_SKF", SmallReport);

        Assert.StartsWith(CompatibilityReportUrl.NewIssueUrl + "?title=", url);
        Assert.Contains(Uri.EscapeDataString("[Compatibility] AN16-61 (EV9_SKF)"), url);
        Assert.Contains("&body=", url);
        Assert.True(CompatibilityReportUrl.IsCompatibilityUrl(url));
    }

    [Fact]
    public void AShortReportSurvivesTheRoundTripUnchanged()
    {
        var url = CompatibilityReportUrl.Build("AN16-61", "EV9_SKF", SmallReport);
        var body = DecodeBody(url);

        Assert.Equal(SmallReport.Trim(), body);
    }

    [Theory]
    [InlineData("°C")]
    [InlineData("| table | cell |")]
    [InlineData("a & b")]
    [InlineData("line one\nline two")]
    [InlineData("100 % #1 ?x=1")]
    [InlineData("ünïcode · 温度")]
    [InlineData("emoji 😀 pair")]
    public void EverythingThatWouldBreakAUrlIsEscaped(string text)
    {
        var url = CompatibilityReportUrl.Build("M", "B", text);
        var body = DecodeBody(url);

        Assert.Equal(text, body);

        // The characters that would end or split the query are not in the raw URL; only their escapes are.
        Assert.DoesNotContain("&body=a & b", url);
        Assert.DoesNotContain("\n", url);
        Assert.DoesNotContain(" ", url);
        Assert.DoesNotContain("°", url);
        Assert.DoesNotContain("|", url);
    }

    [Fact]
    public void CarriageReturnsAreNormalisedSoTheBodyHasOneNewlinePerLine()
    {
        var url = CompatibilityReportUrl.Build("M", "B", "line one\r\nline two\rline three");

        Assert.Equal("line one\nline two\nline three", DecodeBody(url));
    }

    [Fact]
    public void ALongReportIsCutWithANoteAtTheTopSayingWhereTheRestIs()
    {
        var huge = string.Concat(Enumerable.Repeat(SmallReport, 200));
        var url = CompatibilityReportUrl.Build("AN16-61", "EV9_SKF", huge);

        Assert.True(url.Length <= CompatibilityReportUrl.MaximumUrlLength, $"length {url.Length}");
        Assert.True(CompatibilityReportUrl.IsCompatibilityUrl(url));

        var body = DecodeBody(url);
        Assert.StartsWith(CompatibilityReportUrl.CutNote(null), body);
        Assert.Contains("clipboard", body[..CompatibilityReportUrl.CutNote(null).Length]);

        // The kept part is real report text, not a mangled escape: it still starts at the beginning.
        Assert.Contains("### NitroLite hardware report", body);
    }

    [Fact]
    public void ASavedReportIsNamedInTheNoteInsteadOfTheClipboard()
    {
        var huge = string.Concat(Enumerable.Repeat(SmallReport, 200));
        const string name = "hardware-report-AN515-53-20261211-1358.md";
        var url = CompatibilityReportUrl.Build("AN16-61", "EV9_SKF", huge, name);

        Assert.True(url.Length <= CompatibilityReportUrl.MaximumUrlLength, $"length {url.Length}");
        var body = DecodeBody(url);

        Assert.StartsWith(CompatibilityReportUrl.CutNote(name), body);
        Assert.Contains(name, body[..CompatibilityReportUrl.CutNote(name).Length]);
        Assert.Contains("attach", body[..CompatibilityReportUrl.CutNote(name).Length]);

        // Nothing in the note reads like a request to paste, because a file is what the issue asks for now.
        Assert.DoesNotContain("clipboard", body[..CompatibilityReportUrl.CutNote(name).Length]);
    }

    [Theory]
    [InlineData("AN515-53", "hardware-report-AN515-53-20261211-1358.md")]
    [InlineData("Nitro AN515-53", "hardware-report-NitroAN515-53-20261211-1358.md")]
    // A pasted or padded model field cannot smuggle a path separator or a doubled dash into a file name.
    [InlineData("  an515--53  ", "hardware-report-an515-53-20261211-1358.md")]
    [InlineData("AN515-53/../x", "hardware-report-AN515-53x-20261211-1358.md")]
    public void TheSavedReportIsNamedAfterTheModelAndTheMoment(string model, string expected)
    {
        var name = CompatibilityReportUrl.ReportFileName(model, new DateTimeOffset(2026, 12, 11, 13, 58, 0, TimeSpan.Zero));

        Assert.Equal(expected, name);
    }

    [Fact]
    public void ASavedReportWithNoModelStillGetsAFileName()
    {
        Assert.Equal("hardware-report-machine-20261211-1358.md",
            CompatibilityReportUrl.ReportFileName(null, new DateTimeOffset(2026, 12, 11, 13, 58, 0, TimeSpan.Zero)));
        Assert.Equal("hardware-report-machine-20261211-1358.md",
            CompatibilityReportUrl.ReportFileName("///", new DateTimeOffset(2026, 12, 11, 13, 58, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void FitInLinkSaysWhichReportsNeedAFile()
    {
        Assert.True(CompatibilityReportUrl.FitsInLink("AN16-61", "EV9_SKF", SmallReport));
        Assert.False(CompatibilityReportUrl.FitsInLink("AN16-61", "EV9_SKF",
            string.Concat(Enumerable.Repeat(SmallReport, 200))));

        // The answer and the built link have to agree: a report that fits reaches the issue with no note in front.
        Assert.False(DecodeBody(CompatibilityReportUrl.Build("AN16-61", "EV9_SKF", SmallReport))
            .StartsWith(CompatibilityReportUrl.CutNote(null), StringComparison.Ordinal));
        Assert.StartsWith(CompatibilityReportUrl.CutNote(null),
            DecodeBody(CompatibilityReportUrl.Build("AN16-61", "EV9_SKF", string.Concat(Enumerable.Repeat(SmallReport, 200)))));
    }

    [Fact]
    public void ACutBodyNeverEndsWithHalfATableRow()
    {
        // Issue #21: the link was cut in the middle of the USB HID row, and `| unnamed vendor | 0xDEED:0xFEED |` was
        // the last line of a public issue — a table row missing three of its five cells.
        var report = string.Join("\n", Enumerable.Range(1, 400).Select(i => $"| device {i} | 0x1025:{i:X4} | 0xFF00 | 1 |"));
        var body = DecodeBody(CompatibilityReportUrl.Build("AN515-53", "Freed_CFS", report));

        var kept = body[CompatibilityReportUrl.CutNote(null).Length..].TrimStart('\n');
        Assert.NotEqual("", kept);
        foreach (var line in kept.Split('\n'))
            Assert.True(line.Length == 0 || line.EndsWith('|'), $"half a row survived the cut: {line}");
    }

    [Fact]
    public void AReportThatDoesNotFit_StillCarriesTheReadBackTable()
    {
        // Issue 19: the body of an AN515-58 report was cut after the USB HID table, and the read-back policy, the one
        // table that says which controls were switched off, was lost with it. The report now puts that table before
        // the tables that only describe the machine. This is the proof that the order is worth something: a report
        // with the same head still reaches the issue with the table, to its last row.
        var identity = new DeviceIdentity
        {
            Manufacturer = "Acer",
            Model = "Nitro AN515-58",
            ModelCode = "AN515-58",
            ModelFamily = "Type1Family",
            BoardProduct = "Jimny_ADH",
            BiosVendor = "Insyde Corp.",
            BiosVersion = "2.21",
            CpuVendor = CpuVendor.Intel,
            IsAcer = true
        };
        var catalog = ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null, out _);

        var snapshot = new CapabilitySnapshot
        {
            CacheKey = "AN515-58|2.21",
            ProfileId = "nitro-5-an515",
            ProfileSource = "remote",
            ProfileMatchBasis = "exact model",
            // The table's own note for this model, so the test spends what a real report spends on it.
            ProfileNotes = catalog.Match(identity).Notes,
            Sensors = new SensorLayout
            {
                Supported = true,
                CpuTempSensor = 1,
                CpuFanRpmSensor = 2,
                Sys1TempSensor = 3,
                GpuFanRpmSensor = 6,
                GpuTempSensor = 10
            },
            MaxCpuFanRpm = 5800,
            MaxGpuFanRpm = 5600,
            Capabilities = new[]
            {
                HardwareProbeResult.AccessDenied(CapabilitySnapshot.WmiGamingFunction, "dynamic class, instance needs elevation"),
                HardwareProbeResult.Unsupported(CapabilitySnapshot.WmiBatteryChargeLimit, "WMID_GUID5 not registered (4 Acer classes)"),
                HardwareProbeResult.Unknown(CapabilitySnapshot.MuxSwitch, "dgpu_mode_capability not readable"),
                HardwareProbeResult.Unknown(CapabilitySnapshot.KeyboardZones, "KeyBoardArea not readable"),
                HardwareProbeResult.Unknown(CapabilitySnapshot.GpuOverclock, "GPU_OC_Support not readable"),
                HardwareProbeResult.Supported(CapabilitySnapshot.ProfileMatch, "nitro-5-an515 (remote)")
            },
            Wmi = new AcerWmiProbeResult
            {
                ClassPresent = true,
                DynamicClass = true,
                InstanceAccessDenied = true,
                Methods = Enumerable.Range(1, 25).Select(i => $"Method{i}").ToArray(),
                Signatures = Enumerable.Range(1, 25).Select(i => $"Method{i}(input:UInt32) -> output:UInt64").ToArray()
            },
            AcerClassGuids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["AcerGenericEvent"] = "{2E6B3CE2-6A58-4AF2-8767-4640CA8A38E3}",
                ["AcerGamingFunction"] = "{7A4DDFE7-5B5D-40B4-8595-4408E0CC7F56}",
                ["AcerGenericMethod"] = "{1EA0BC57-521E-461B-A7A9-5D36F141A82A}",
                ["AcerBiosConfigurationTool"] = "{4BB53443-488A-430D-A25C-874660E23BDD}"
            }
        };
        var context = new HardwareReportContext
        {
            BackendCapabilities = new HardwareCapabilities
            {
                Backend = "WMI",
                FanControl = true,
                OperatingModeControl = true,
                KeyboardLighting = true,
                MuxSwitchOverWmi = true,
                CoolBoost = true,
                WinKeyLock = true,
                SupportedModeMask = 0x3300,
                SupportedOperatingModes = new[]
                {
                    OperatingMode.Quiet, OperatingMode.Default, OperatingMode.Extreme, OperatingMode.Turbo
                }
            },
            // Nine collections, as on an AN16-61: the list is what filled the link on the reporter's machine.
            UsbHid = Enumerable.Range(1, 9).Select(i => new UsbHidDevice
            {
                VendorId = 0x1025,
                ProductId = 0x1740 + i,
                UsagePage = 0xFF00,
                Usage = 1
            }).ToList(),
            KeyboardLighting = new[] { "AN515-58|2.21 | wmi — SetGamingRgbKb read-back matched" }
        };

        var report = HardwareReport.BuildMarkdown(
            snapshot, context.BackendCapabilities, new ReadBackPolicy(new AppSettings(), _ => Task.CompletedTask),
            sensorProbeRan: true, identity: identity, backend: "active WMI; AASSvc not connected; direct WMI running",
            context: context);
        var url = CompatibilityReportUrl.Build("AN515-58", "Jimny_ADH", CompatibilityReportUrl.SanitizeReport(report));

        Assert.True(url.Length <= CompatibilityReportUrl.MaximumUrlLength, $"length {url.Length}");
        var body = DecodeBody(url);

        // Too long for the link, as on the reporter's machine, and the note at the top says where the rest is.
        Assert.StartsWith(CompatibilityReportUrl.CutNote(null), body);

        // The read-back table arrived whole. Its last row is the one the old order lost first.
        foreach (var capability in ReadBackPolicy.AllCapabilities)
            Assert.Contains($"| {capability} | 0 | active |", body);

        // What the cut costs instead: the description of the machine, which the clipboard copy still has.
        Assert.DoesNotContain("| Acer WMI methods |", body);
        Assert.Contains("| Acer WMI methods |", report);

        // A busy session also spends URL space on the summary and the saved file name. Supply the
        // controls directly so the test doesn't depend on what other tests put in SessionVerification.Shared.
        var busyReport = report + "\n\n**Unconfirmed controls this session**\n\n"
            + string.Join("\n", Enumerable.Range(1, 8).Select(i => $"- Control {i}: {new string('x', 150)}"));
        var fileName = CompatibilityReportUrl.ReportFileName("AN515-58", DateTimeOffset.UnixEpoch);
        var busyUrl = CompatibilityReportUrl.Build("AN515-58", "Jimny_ADH", busyReport, fileName);
        Assert.True(busyUrl.Length <= CompatibilityReportUrl.MaximumUrlLength);
        var busyBody = DecodeBody(busyUrl);
        Assert.StartsWith(CompatibilityReportUrl.CutNote(fileName), busyBody);
        Assert.Contains("- Unconfirmed controls:", busyBody);
        foreach (var capability in ReadBackPolicy.AllCapabilities)
            Assert.Contains($"| {capability} | 0 | active |", busyBody);
    }

    [Fact]
    public void TheCutNeverSplitsASurrogatePair()
    {
        // A body of surrogate pairs at the exact edge of the budget is the case that would leave a lone half in the
        // issue and render as a replacement character. No line to break at, so the character boundary is the only one.
        var emoji = string.Concat(Enumerable.Repeat("😀", 4000));
        var url = CompatibilityReportUrl.Build("M", "B", emoji);
        var body = DecodeBody(url);

        Assert.True(url.Length <= CompatibilityReportUrl.MaximumUrlLength);
        Assert.DoesNotContain('\uFFFD', body);

        var kept = body[CompatibilityReportUrl.CutNote(null).Length..].TrimStart('\n');
        Assert.True(kept.Length % 2 == 0, $"a lone surrogate survived the cut: length {kept.Length}");
        for (int i = 0; i < kept.Length; i += 2) Assert.True(char.IsSurrogatePair(kept, i));
    }

    [Fact]
    public void AnEmptyReportStillProducesAUsableTitleOnlyLink()
    {
        var url = CompatibilityReportUrl.Build("AN16-61", "EV9_SKF", null);

        Assert.Equal(CompatibilityReportUrl.NewIssueUrl + "?title="
                     + Uri.EscapeDataString("[Compatibility] AN16-61 (EV9_SKF)") + "&body=", url);
        Assert.True(CompatibilityReportUrl.IsCompatibilityUrl(url));
    }

    [Fact]
    public void NothingPrivateCanReachTheLink()
    {
        var url = CompatibilityReportUrl.Build("AN16-61", "EV9_SKF", SmallReport);

        foreach (var fragment in CompatibilityReportUrl.ForbiddenFragments)
            Assert.DoesNotContain(fragment, url, StringComparison.OrdinalIgnoreCase);

        // The title comes from SMBIOS strings, and SMBIOS is where a serial number sometimes hides. A model code and a
        // board name are kept; a serial-shaped value in the same field is not this builder's job to guess at, so the
        // test pins the one thing it can promise: the link is the title plus the report, nothing else.
        Assert.Equal(
            CompatibilityReportUrl.NewIssueUrl + "?title="
            + Uri.EscapeDataString(CompatibilityReportUrl.BuildTitle("AN16-61", "EV9_SKF"))
            + "&body=" + Uri.EscapeDataString(SmallReport.Trim()),
            url);
    }

    [Fact]
    public void IsCompatibilityUrlRejectsAnythingElse()
    {
        Assert.False(CompatibilityReportUrl.IsCompatibilityUrl(null));
        Assert.False(CompatibilityReportUrl.IsCompatibilityUrl(""));
        Assert.False(CompatibilityReportUrl.IsCompatibilityUrl("https://example.com/issues/new?title=x"));
        Assert.False(CompatibilityReportUrl.IsCompatibilityUrl("javascript:alert(1)"));
        Assert.False(CompatibilityReportUrl.IsCompatibilityUrl(
            CompatibilityReportUrl.NewIssueUrl + "?title=" + new string('x', CompatibilityReportUrl.MaximumUrlLength)));
    }

    [Fact]
    public void DescribeLengthNeverPrintsTheReportItself()
    {
        var url = CompatibilityReportUrl.Build("AN16-61", "EV9_SKF", SmallReport);
        var text = CompatibilityReportUrl.DescribeLength(url);

        Assert.Contains(
            url.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), text, StringComparison.Ordinal);
        Assert.Contains(
            CompatibilityReportUrl.MaximumUrlLength.ToString(System.Globalization.CultureInfo.InvariantCulture),
            text,
            StringComparison.Ordinal);
        Assert.DoesNotContain("###", text);
    }

    /// <summary>The body of a built URL, decoded the way GitHub decodes it.</summary>
    private static string DecodeBody(string url)
    {
        var at = url.IndexOf("&body=", StringComparison.Ordinal);
        Assert.True(at > 0, "the URL carries no body");
        return Uri.UnescapeDataString(url[(at + "&body=".Length)..]);
    }

    private const string RealisticReport =
        "### NitroLite hardware report\n\n| Application | |\n| --- | --- |\n| NitroLite | 1.4.5 |\n| Windows | 10.0.26100 (X64) |\n\n"
        + "| Device | |\n| --- | --- |\n| Model | Nitro AN515-53 |\n| Model code | AN515-53 |\n| Board | Freed_CFS |\n| BIOS | Insyde Corp. 1.28 |\n\n"
        + "| Profile | |\n| --- | --- |\n| Matched | nitro-5-an515 (remote) |\n| Match evidence | exact model |\n\n"
        + "| Backend | |\n| --- | --- |\n| State | active WMI; AASSvc not connected |\n\n"
        + "| Capability | Outcome | Detail |\n| --- | --- | --- |\n| wmi.gaming | Supported | ok |\n| wmi.battery | Unsupported | none |\n| mux.switch | Unknown | n/a |\n\n"
        + "| Other | A | B |\n| --- | --- | --- |\n| x | Unknown | y |\n\n"
        + "| Sensors | |\n| --- | --- |\n| Runtime verification | runtime-verified (2 samples) |\n\n"
        + "**Unconfirmed controls this session**\n\n- fan.write: not read back\n- rgb.zone: not read back\n\n";

    [Fact]
    public void TheSummaryPicksTheKeyRowsAndLeavesOutWhatTheReportLacks()
    {
        var summary = CompatibilityReportUrl.BuildSummary(RealisticReport);

        Assert.StartsWith("### Summary", summary);
        // The model, board, BIOS and versions open the report itself and survive any cut: repeating them here took the
        // room of the read-back table in a cut body, which is what failed the 1.4.6 release run.
        Assert.DoesNotContain("Model", summary);
        Assert.DoesNotContain("Board", summary);
        Assert.DoesNotContain("BIOS", summary);
        Assert.DoesNotContain("Versions", summary);
        Assert.Contains("- Matched: nitro-5-an515 (remote)", summary);
        Assert.Contains("- Match evidence: exact model", summary);
        Assert.Contains("- State: active WMI; AASSvc not connected", summary);
        Assert.Contains("- Unsupported: wmi.battery\n", summary);
        Assert.Contains("- Unknown: mux.switch\n", summary);
        Assert.DoesNotContain("wmi.gaming", summary);
        // A row of some other table with the word Unknown in it is not a capability.
        Assert.DoesNotContain("x\n", summary);
        Assert.Contains("- Runtime verification: runtime-verified (2 samples)", summary);
        Assert.Contains("  - fan.write: not read back", summary);
        Assert.Contains("  - rgb.zone: not read back", summary);

        var partial = CompatibilityReportUrl.BuildSummary("| Profile | |\n| --- | --- |\n| Matched | nitro-5-an515 (remote) |\n");
        Assert.Equal("### Summary\n\n- Matched: nitro-5-an515 (remote)", partial);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nothing of interest\n| a | b |\n")]
    public void TheSummaryOfAReportWithNoKnownKeyIsEmpty(string? report) =>
        Assert.Equal("", CompatibilityReportUrl.BuildSummary(report));

    [Fact]
    public void ACutBodyIsNoteThenSummaryThenReport()
    {
        var huge = RealisticReport + string.Concat(Enumerable.Repeat(SmallReport, 200));
        var url = CompatibilityReportUrl.Build("AN515-53", "Freed_CFS", huge, "hardware-report-x.md");
        var body = DecodeBody(url);

        Assert.True(url.Length <= CompatibilityReportUrl.MaximumUrlLength, $"length {url.Length}");
        var note = body.IndexOf("> **Before you submit:**", StringComparison.Ordinal);
        var summary = body.IndexOf("### Summary", StringComparison.Ordinal);
        var report = body.IndexOf("### NitroLite hardware report", StringComparison.Ordinal);
        Assert.Equal(0, note);
        Assert.True(summary > note && report > summary, $"order {note} {summary} {report}");
        Assert.Contains("application log", body[..summary]);
    }

    [Fact]
    public void AReportThatFitsGetsNoSummary()
    {
        Assert.True(CompatibilityReportUrl.FitsInLink("AN16-61", "EV9_SKF", SmallReport));
        var body = DecodeBody(CompatibilityReportUrl.Build("AN16-61", "EV9_SKF", SmallReport, "f.md"));

        Assert.Equal(SmallReport.Trim(), body);
    }

    [Fact]
    public void ALongSummaryIsCappedSoTheReportStillShowsAfterIt()
    {
        var controls = string.Join("\n", Enumerable.Range(1, 60).Select(i => $"- control.{i}: " + new string('z', 150)));
        var report = "| Device | |\n| --- | --- |\n| Board | Freed_CFS |\n\n| Fan | CPU 7000 RPM |\n| Fan | GPU 6000 RPM |\n\n**Unconfirmed controls this session**\n\n" + controls + "\n\n"
                     + string.Concat(Enumerable.Repeat("| Fan | CPU 7000 RPM |\n", 400));
        var url = CompatibilityReportUrl.Build("AN515-53", "Freed_CFS", report, "f.md");
        var body = DecodeBody(url);

        Assert.True(url.Length <= CompatibilityReportUrl.MaximumUrlLength, $"length {url.Length}");
        Assert.Contains("### Summary", body);
        Assert.Contains("| Fan | CPU 7000 RPM |", body);
        Assert.True(body.IndexOf("### Summary", StringComparison.Ordinal) < body.IndexOf("| Fan |", StringComparison.Ordinal));
    }

    [Fact]
    public void ASummaryOfLongValuesIsCutAtAThirdOfTheLink()
    {
        // Every value runs to the 160-character limit and is full of spaces, which cost three characters each once
        // escaped: the summary alone would be well past a third of the link.
        var wordy = string.Concat(Enumerable.Repeat("a ", 80));
        var report = string.Join("\n", new[] { "Matched", "Match evidence", "State", "Runtime verification" }
                .Select(k => $"| {k} | {wordy} |"))
            + "\n\n**Unconfirmed controls this session**\n\n"
            + string.Join("\n", Enumerable.Range(1, 8).Select(i => $"- {wordy}{i}"))
            + "\n\n" + string.Concat(Enumerable.Repeat("| Fan | CPU 7000 RPM |\n", 400));
        Assert.True(Uri.EscapeDataString(CompatibilityReportUrl.BuildSummary(report)).Length > 2500);

        var url = CompatibilityReportUrl.Build("AN515-53", "Freed_CFS", report, "f.md");
        var body = DecodeBody(url);
        var summaryEnd = body.IndexOf("| Matched | ", StringComparison.Ordinal);

        Assert.True(url.Length <= CompatibilityReportUrl.MaximumUrlLength, $"length {url.Length}");
        Assert.True(summaryEnd > 0);
        var head = body[..summaryEnd];
        Assert.True(Uri.EscapeDataString(head[head.IndexOf("### Summary", StringComparison.Ordinal)..]).Length <= 2300);
        Assert.Contains("| Fan | CPU 7000 RPM |", body);
    }

    [Fact]
    public void TheNoteSaysTheLogIsThereOnlyWhenAvailable()
    {
        var note = CompatibilityReportUrl.CutNote("f.md");

        Assert.Contains("when available, the end of the application log", note);
    }

    [Fact]
    public void ALinuxReportGivesItsDeviceAndProfileFacts()
    {
        const string linux = "# NitroLite — Linux hardware report\n\n- NitroLite: 1.4.5\n\n## Device (DMI)\n\n- Model: Nitro AN515-58\n"
                             + "- Model code: AN515-58\n- Board: Jimny_ADH\n- BIOS: 2.21 (Insyde)\n\n## Model profile\n- Match evidence: exact model\n\n"
                             + "- Matched: nitro-5-an515\n";
        var summary = CompatibilityReportUrl.BuildSummary(linux);

        // The device facts open the report and are not repeated; the profile facts are what the summary carries.
        Assert.DoesNotContain("Jimny_ADH", summary);
        Assert.Contains("- Matched: nitro-5-an515\n", summary);
        Assert.EndsWith("- Match evidence: exact model", summary);
    }
}
