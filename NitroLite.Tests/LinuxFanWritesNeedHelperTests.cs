using System;
using System.IO;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Wmi;
using NitroLite.Linux;
using NitroLite.Linux.Sysfs;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The decision behind the Linux one-shot <c>--fan</c> refusal (action plan L2): a fan node that only the root helper can
/// write means the helper owns the speed, and it hands the fans back when the command's connection closes.
/// </summary>
public sealed class LinuxFanWritesNeedHelperTests
{
    private static (InMemorySysfsFileSystem Fs, string FanSpeed) SenseMachine()
    {
        var fs = new InMemorySysfsFileSystem();
        var sense = LinuxPaths.Combine(LinuxPaths.LinuwuModuleRoot, LinuxPaths.NitroSense);
        fs.WithDirectory(LinuxPaths.AcpiPlatformRoot);
        fs.WithDirectory(sense);
        var fanSpeed = LinuxPaths.Combine(sense, "fan_speed");
        fs.WithFile(fanSpeed, "0,0\n");
        return (fs, fanSpeed);
    }

    private static LinuxSysfsHardwareController Controller(ISysfsFileSystem fs, InMemorySysfsFileSystem probeFs)
    {
        var catalog = ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null, out _);
        var caps = new LinuxCapabilityProbe(probeFs, catalog).Probe();
        Assert.NotNull(caps.Nodes.FanSpeed ?? caps.Nodes.AcerPwmCpuEnable);
        return new LinuxSysfsHardwareController(fs, caps, new ReadBackPolicy(new AppSettings()));
    }

    private static LinuxHelperClient NoHelper() =>
        new(Path.Combine(Path.GetTempPath(), $"nl-none-{Guid.NewGuid():N}.sock"));

    [Fact]
    public void AFanNodeOnlyTheHelperCanWrite_NeedsTheHelper()
    {
        var (fs, fanSpeed) = SenseMachine();
        fs.DenyWrite(fanSpeed);
        using var helper = NoHelper();
        using var controller = Controller(new HelperBackedFileSystem(fs, helper), fs);

        Assert.True(controller.FanWritesNeedHelper);
    }

    [Fact]
    public void AFanNodeTheUserCanWriteDirectly_DoesNotNeedTheHelper()
    {
        var (fs, _) = SenseMachine();
        using var helper = NoHelper();
        using var controller = Controller(new HelperBackedFileSystem(fs, helper), fs);

        Assert.False(controller.FanWritesNeedHelper);
    }

    [Fact]
    public void WithNoHelperAtAll_TheHelperIsNotNeeded()
    {
        var (fs, fanSpeed) = SenseMachine();
        fs.DenyWrite(fanSpeed);
        using var controller = Controller(fs, fs);

        Assert.False(controller.FanWritesNeedHelper);
    }
}
