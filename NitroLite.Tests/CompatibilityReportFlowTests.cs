using System;
using System.IO;
using System.Linq;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Desktop;
using NitroLite.Desktop.ViewModels;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The compatibility button as the user presses it: a report that fits the link goes into the link alone, and a report
/// that does not is written beside the log first, so the issue opens with the file's name in front of it.
/// </summary>
/// <remarks>
/// The two issues that came back cut (#19, #21) were not a URL limit anybody can move: the note asking for a paste sat
/// under a report that looked finished. What the button promises now is a file the user can find and attach, and the
/// tests below hold it to that — the file has the report, the folder it is in was opened, and the note names it.
/// </remarks>
public class CompatibilityReportFlowTests
{
    private const string SmallReport =
        "### NitroLite hardware report\n\n| Device | |\n| --- | --- |\n| Model | Nitro AN515-53 |\n";

    /// <summary>A platform that answers the report with whatever the test hands it.</summary>
    private sealed class FakePlatform(string report) : IPlatformSnapshot
    {
        public DeviceIdentity Identity { get; } = new()
        {
            Manufacturer = "Acer",
            Model = "Nitro AN515-53",
            ModelCode = "AN515-53",
            ModelFamily = "Acer Nitro 5",
            BoardProduct = "Freed_CFS",
            BiosVersion = "1.28",
            CpuVendor = CpuVendor.Intel,
            IsAcer = true
        };

        public string Tier => "wmi";
        public bool NeedsUdevRule => false;
        public IReadOnlyList<string> Notes => Array.Empty<string>();
        public bool NegativeAnswersAreConclusive => true;
        public string BuildHardwareReport(HardwareReportContext? context = null) => report;
    }

    private static (MainViewModel Vm, Phase3Fakes.UrlCapturer Urls) Create(string report)
    {
        var urls = new Phase3Fakes.UrlCapturer();
        var path = Path.Combine(Path.GetTempPath(), $"nitrolite-report-{Guid.NewGuid():N}.json");
        var vm = new MainViewModel(new AppSettings(), null, new FakePlatform(report), path, urlOpener: urls.Capture);
        return (vm, urls);
    }

    /// <summary>A report long enough that the escaped body cannot fit the link, as every real machine's does.</summary>
    private static string LongReport() => string.Concat(Enumerable.Repeat(
        "| Fan | CPU 7000 RPM |\n| --- | --- |\n| Mode | balanced |\n| Sensors | cpu=1 gpu=10 |\n", 300));

    private static string[] SavedReports() =>
        Directory.GetFiles(AppPaths.DataDirectory, "hardware-report-*.md");

    [Fact]
    public void AReportThatFits_IsLinkedWithNoFileAndNoFolder()
    {
        var (vm, urls) = Create(SmallReport);
        using (vm)
        {
            var before = SavedReports();
            vm.ReportCompatibilityCommand.Execute(null);

            Assert.Single(urls.OpenedUrls);
            var url = urls.OpenedUrls[0];
            Assert.True(CompatibilityReportUrl.IsCompatibilityUrl(url));
            Assert.Contains(Uri.EscapeDataString(SmallReport.Trim()), url, StringComparison.Ordinal);

            // Nothing was saved: a report the link carries whole needs no second copy on disk.
            Assert.Equal(before, SavedReports());
            Assert.Equal(vm.Labels.CompatibilityReportOpened, vm.Status);
        }
    }

    [Fact]
    public void AReportThatDoesNotFit_IsSavedAndTheFolderOpensBeforeTheIssue()
    {
        var report = LongReport();
        var (vm, urls) = Create(report);
        using (vm)
        {
            try
            {
                vm.ReportCompatibilityCommand.Execute(null);

                // Two windows, in this order: the folder holding the file, then the issue that names it.
                Assert.Equal(2, urls.OpenedUrls.Count);
                Assert.Equal(AppPaths.DataDirectory, urls.OpenedUrls[0]);

                var url = urls.OpenedUrls[1];
                Assert.True(url.Length <= CompatibilityReportUrl.MaximumUrlLength, $"length {url.Length}");
                var body = Uri.UnescapeDataString(url[(url.IndexOf("&body=", StringComparison.Ordinal) + "&body=".Length)..]);

                // The note leads, so it is read before Submit rather than after it.
                Assert.StartsWith("> **Before you submit:**", body);
                Assert.DoesNotContain("clipboard", body[..body.IndexOf('\n', StringComparison.Ordinal)]);

                var name = Path.GetFileName(Assert.Single(SavedReports()));
                Assert.Contains(name, body[..(body.IndexOf('\n', StringComparison.Ordinal) + 1)], StringComparison.Ordinal);

                // And the file holds the whole report, not the part the link could carry.
                var saved = File.ReadAllText(Path.Combine(AppPaths.DataDirectory, name));
                Assert.StartsWith(CompatibilityReportUrl.SanitizeReport(vm.HardwareReportText).TrimEnd(), saved, StringComparison.Ordinal);
                Assert.Contains("## Application log", saved, StringComparison.Ordinal);
                Assert.True(saved.Length > body.Length);

                Assert.Equal(vm.Labels.CompatibilityReportOpened, vm.Status);

            }
            finally
            {
                // The shared data folder is the test run's own throw-away one, but the files are this test's to clean up,
                // even when an assert above fails, so a later run does not find a stray report.
                foreach (var file in SavedReports()) File.Delete(file);
            }
        }
    }

    [Fact]
    public void TheSavedFileEndsWithTheScrubbedTailOfTheLog()
    {
        var (vm, _) = Create(LongReport());
        using (vm)
        {
            try
            {
                var user = Environment.UserName;
                var log = string.Join("\n", Enumerable.Range(1, 600).Select(i => $"line {i}"))
                          + $"\nopened C:\\Users\\{user}\\AppData\\x on {Environment.MachineName}";
                vm.ReportLogReader = () => log;

                vm.ReportCompatibilityCommand.Execute(null);

                var saved = File.ReadAllText(Assert.Single(SavedReports()));
                Assert.Contains("line 600", saved, StringComparison.Ordinal);
                Assert.DoesNotContain("line 100\n", saved, StringComparison.Ordinal);
                Assert.DoesNotContain($"Users\\{user}", saved, StringComparison.OrdinalIgnoreCase);
                if (Environment.MachineName.Length >= 3)
                    Assert.DoesNotContain(Environment.MachineName, saved, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                foreach (var file in SavedReports()) File.Delete(file);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMissingOrUnreadableLogStillLeavesTheFile(bool throws)
    {
        var (vm, urls) = Create(LongReport());
        using (vm)
        {
            try
            {
                vm.ReportLogReader = throws ? () => throw new IOException("locked") : () => null;

                vm.ReportCompatibilityCommand.Execute(null);

                Assert.Equal(2, urls.OpenedUrls.Count);
                var saved = File.ReadAllText(Assert.Single(SavedReports()));
                Assert.StartsWith(CompatibilityReportUrl.SanitizeReport(vm.HardwareReportText).TrimEnd(), saved, StringComparison.Ordinal);
                Assert.Contains("no log available", saved, StringComparison.Ordinal);
            }
            finally
            {
                foreach (var file in SavedReports()) File.Delete(file);
            }
        }
    }
}
