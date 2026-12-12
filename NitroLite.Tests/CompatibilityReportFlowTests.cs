using System;
using System.IO;
using System.Linq;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Desktop;
using NitroLite.Desktop.ViewModels;
using Xunit;

namespace NitroLite.Tests;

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
            // A code no other test uses: HardwareMatrixAndChaosTests presses every command, this button included, and
            // writes its own reports into the same folder while these tests run.
            ModelCode = "FLOWTEST",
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
        Directory.GetFiles(AppPaths.ReportsDirectory, "system-report-FLOWTEST-*.md");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Report_OpensRequiredFormAndSavesFullDiagnostics(bool large)
    {
        var report = large ? LongReport() : SmallReport;
        var (vm, urls) = Create(report);
        using (vm)
        {
            try
            {
                await vm.ReportCompatibilityCommand.ExecuteAsync(null);

                // Two windows, in this order: the folder holding the file, then the GitHub form.
                Assert.Equal(2, urls.OpenedUrls.Count);
                Assert.Equal(Path.Combine(AppPaths.DataDirectory, "Reports"), urls.OpenedUrls[0]);

                var url = urls.OpenedUrls[1];
                Assert.True(url.Length <= CompatibilityReportUrl.MaximumUrlLength, $"length {url.Length}");
                Assert.True(CompatibilityReportUrl.IsCompatibilityUrl(url));
                Assert.Contains("&template=compatibility.yml", url, StringComparison.Ordinal);
                Assert.DoesNotContain("&body=", url, StringComparison.Ordinal);
                var name = Path.GetFileName(Assert.Single(SavedReports()));
                Assert.False(File.Exists(Path.Combine(AppPaths.DataDirectory, name)));
                var saved = File.ReadAllText(Path.Combine(urls.OpenedUrls[0], name));
                Assert.StartsWith(CompatibilityReportUrl.SanitizeReport(vm.HardwareReportText).TrimEnd(), saved, StringComparison.Ordinal);
                Assert.Contains("## Application log", saved, StringComparison.Ordinal);
                Assert.True(saved.Length >= report.TrimEnd().Length);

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
    public async Task RepeatedReportsKeepThePreviousObservations()
    {
        var (vm, _) = Create(SmallReport);
        using (vm)
        {
            try
            {
                vm.ReportLogReader = () => "before the change";
                await vm.ReportCompatibilityCommand.ExecuteAsync(null);
                var previous = Assert.Single(SavedReports());
                vm.ReportLogReader = () => "after the change";
                await vm.ReportCompatibilityCommand.ExecuteAsync(null);
                Assert.False(vm.PreparingReport);
                Assert.Contains("before the change", File.ReadAllText(previous));
                Assert.Contains("after the change", File.ReadAllText(Assert.Single(SavedReports(), p => p != previous)));
            }
            finally
            {
                foreach (var file in SavedReports()) File.Delete(file);
            }
        }
    }

    [Fact]
    public async Task TheSavedFileIncludesTheEntireScrubbedLogOnce()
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

                await vm.ReportCompatibilityCommand.ExecuteAsync(null);

                var saved = File.ReadAllText(Assert.Single(SavedReports()));
                Assert.Contains("line 600", saved, StringComparison.Ordinal);
                Assert.Contains("line 1\n", saved, StringComparison.Ordinal);
                Assert.Equal(2, saved.Split("## Application log").Length);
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
    public async Task AMissingOrUnreadableLogStillLeavesTheFile(bool throws)
    {
        var (vm, urls) = Create(LongReport());
        using (vm)
        {
            try
            {
                vm.ReportLogReader = throws ? () => throw new IOException("locked") : () => null;

                await vm.ReportCompatibilityCommand.ExecuteAsync(null);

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
