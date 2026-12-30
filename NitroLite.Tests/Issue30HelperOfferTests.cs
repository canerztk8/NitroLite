using System.IO;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Desktop.ViewModels;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// Issue 30: on a model whose mode is written to the embedded controller the mode cards work while the Acer service is
/// silent, so the lock note that carried the direct-control button never shows. Fans and MUX then had no way back.
/// </summary>
public class Issue30HelperOfferTests
{
    private sealed class FakeDirectWmi : IDirectWmiControl
    {
        public Action? OnStart { get; set; }
        public bool IsAvailable { get; set; }
        public string StatusText => "";
        public bool HelperFolderRefused => false;

        public Task<bool> StartAsync(CancellationToken cancellationToken = default)
        {
            OnStart?.Invoke();
            IsAvailable = true;
            return Task.FromResult(true);
        }
    }

    private sealed class FakeSnapshot : IPlatformSnapshot
    {
        public DeviceIdentity Identity { get; } = new() { Manufacturer = "Acer", Model = "Nitro ANV16-I31" };
        public string Tier => "wmi";
        public bool NeedsUdevRule => false;
        public IReadOnlyList<string> Notes => Array.Empty<string>();
        public bool NegativeAnswersAreConclusive => false;
        public string BuildHardwareReport(HardwareReportContext? context = null) => "";
    }

    private sealed class FakeRescan : IRescannableBackend
    {
        public void ResetReadBackCounters() { }
        public IPlatformSnapshot Snapshot { get; } = new FakeSnapshot();
        public bool PermissionHintRaised => false;
    }

    // What the ANV16-I31 answered: modes through the controller, everything that needs the service or the helper off.
    private static HardwareCapabilities EcModesOnly => new()
    {
        Backend = "AASSvc",
        ServiceAvailable = false,
        OperatingModeControl = true,
        SupportedOperatingModes = [OperatingMode.Quiet, OperatingMode.Default, OperatingMode.Turbo]
    };

    private static MainViewModel Page(Phase3Fakes.StubHardware hardware, IDirectWmiControl? wmi, bool useDirectWmi = true) =>
        new(new AppSettings { UseDirectWmiBackend = useDirectWmi }, hardware, null,
            Path.Combine(Path.GetTempPath(), "nitrolite-issue30-" + Guid.NewGuid().ToString("N") + ".json"),
            rescan: new FakeRescan(), directWmi: wmi, powerState: () => (true, 80));

    [Fact]
    public async Task ModesWorkButFansDoNot_TheDirectStartIsStillOffered_UntilTheHelperIsUp()
    {
        var hardware = new Phase3Fakes.StubHardware { Capabilities = EcModesOnly };
        var wmi = new FakeDirectWmi
        {
            OnStart = () => hardware.Capabilities = EcModesOnly with
            {
                Backend = "WMI", ServiceAvailable = true, FanControl = true, MuxSwitch = true
            }
        };
        using var vm = Page(hardware, wmi);
        await vm.InitializeAsync();

        Assert.False(vm.HasModeLockNote);
        Assert.False(vm.CanOfferDirectWmiForModes);
        Assert.True(vm.CanOfferDirectWmiForHardware);
        Assert.Equal(vm.Labels.MuxNotReadNote, vm.MuxNote);

        await vm.StartDirectWmiCommand.ExecuteAsync(null);

        Assert.False(vm.CanOfferDirectWmiForHardware);
        Assert.True(vm.FanControlAvailable);
        Assert.True(vm.MuxAvailable);
    }

    [Fact]
    public async Task WithTheBackendOff_OrNoDirectBackend_NothingIsOffered()
    {
        using var off = Page(new Phase3Fakes.StubHardware { Capabilities = EcModesOnly }, new FakeDirectWmi(), false);
        await off.InitializeAsync();
        using var none = Page(new Phase3Fakes.StubHardware { Capabilities = EcModesOnly }, null);
        await none.InitializeAsync();

        Assert.False(off.CanOfferDirectWmiForHardware);
        Assert.False(none.CanOfferDirectWmiForHardware);
        Assert.Equal(none.Labels.MuxUnavailableNote, none.MuxNote);
    }

    [Fact]
    public async Task AMachineThatAnswered_KeepsTheNoMuxNote()
    {
        var hardware = new Phase3Fakes.StubHardware { Capabilities = EcModesOnly with { ServiceAvailable = true } };
        using var vm = Page(hardware, new FakeDirectWmi());
        await vm.InitializeAsync();

        Assert.False(vm.CanOfferDirectWmiForHardware);
        Assert.Equal(vm.Labels.MuxUnavailableNote, vm.MuxNote);
    }
}
