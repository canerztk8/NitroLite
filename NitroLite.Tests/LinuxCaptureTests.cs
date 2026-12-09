using System.IO;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Wmi;
using NitroLite.Linux;
using NitroLite.Linux.Sysfs;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The capture format written by <c>tools/linux-capture/nitrolite-capture.sh</c>, and the replay that lets the Linux
/// backend run on a recorded machine.
/// </summary>
public class LinuxCaptureTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NitroLite.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static LinuxCapture Sample() => LinuxCapture.LoadFile(
        Path.Combine(RepoRoot(), "tools", "linux-capture", "samples", "an16-41-ubuntu-26.04.txt"));

    private static ProfileCatalog Catalog() =>
        ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null, out _);

    [Fact]
    public void Parse_RebuildsFilesDirectoriesWritabilityAndCommands()
    {
        const string text =
            "NITROLITE-CAPTURE 1\n" +
            "@@ meta captured 2026-11-21T00:00:00Z\n" +
            "@@ dir /sys/class/hwmon/hwmon0\n" +
            "@@ file /sys/class/hwmon/hwmon0/name\n" +
            "| k10temp\n" +
            "@@ file /sys/firmware/acpi/platform_profile\n" +
            "| balanced\n" +
            "@@ ro /sys/firmware/acpi/platform_profile\n" +
            "@@ file /proc/cpuinfo\n" +
            "| model name\t: X\n" +
            "| @@ not a marker\n" +
            "@@ hex /sys/class/hidraw/hidraw0/device/report_descriptor\n" +
            "| 0600ff85a4\n" +
            "@@ which busctl present\n" +
            "@@ cmd busctl --system get-property a b c ActiveProfile\n" +
            "@@ exit 0\n" +
            "| s \"balanced\"\n" +
            "@@ end\n";

        var capture = LinuxCapture.Parse(text);
        var fs = capture.FileSystem;

        Assert.Equal("2026-11-21T00:00:00Z", capture.Captured);
        Assert.True(fs.DirectoryExists("/sys/class/hwmon/hwmon0"));
        Assert.Equal("k10temp", fs.ReadAllText("/sys/class/hwmon/hwmon0/name"));
        Assert.True(fs.FileExists("/sys/firmware/acpi/platform_profile"));
        Assert.False(fs.CanWrite("/sys/firmware/acpi/platform_profile"));
        Assert.Contains("@@ not a marker", fs.ReadAllText("/proc/cpuinfo"));
        Assert.Equal(new byte[] { 0x06, 0x00, 0xFF, 0x85, 0xA4 },
            capture.ReadBytes("/sys/class/hidraw/hidraw0/device/report_descriptor"));

        var runner = capture.Runner;
        Assert.Equal("/usr/bin/busctl", runner.Find("busctl"));
        Assert.Null(runner.Find("nvidia-smi"));
        var result = runner.Run("/usr/bin/busctl", new[] { "--system", "get-property", "a", "b", "c", "ActiveProfile" },
            TimeSpan.FromSeconds(1));
        Assert.True(result.Ok);
        Assert.Equal("s \"balanced\"", result.Output);
        Assert.False(runner.Run("/usr/bin/busctl", new[] { "unrecorded" }, TimeSpan.FromSeconds(1)).Ok);
    }

    [Fact]
    public void Parse_RejectsAFileThatIsNotACapture() =>
        Assert.Throws<FormatException>(() => LinuxCapture.Parse("hello\n"));

    /// <summary>
    /// The real AN16-41 on Ubuntu 26.04 after the udev rule was installed: amd-pmf owns platform_profile and this user
    /// may write it, acer-wmi is loaded without the PredatorSense v4 quirk, there is no Linuwu-Sense, no Acer hwmon
    /// device and no KB5130 keyboard controller.
    /// </summary>
    [Fact]
    public void RealCapture_ProbesLikeTheMachine()
    {
        var capture = Sample();
        var caps = new LinuxCapabilityProbe(capture.FileSystem, Catalog(), capture.PowerProfiles, capture.ReadBytes).Probe();

        Assert.Equal("AN16-41", caps.Identity.ModelCode);
        Assert.True(caps.AcerWmiLoaded);
        Assert.Equal("N", caps.PredatorV4);
        Assert.Equal(KernelSetupHint.EnablePredatorV4, caps.KernelHint);
        Assert.Equal("low-power balanced performance", caps.PlatformProfileChoicesText);

        // The attribute is writable, so it is written directly and the daemon is not needed.
        Assert.False(caps.ModeViaPowerProfiles);
        Assert.False(caps.NeedsUdevRule);
        Assert.True(caps.Hardware.OperatingModeControl);
        Assert.Equal(new[] { OperatingMode.Default, OperatingMode.Turbo, OperatingMode.Eco },
            caps.Hardware.SupportedOperatingModes);

        Assert.False(caps.Hardware.FanControl);
        Assert.False(caps.Hardware.KeyboardLighting);
        Assert.Null(caps.Nodes.HidrawKeyboard);
    }

    [Fact]
    public async Task RealCapture_ModeSwitchWritesPlatformProfile()
    {
        var capture = Sample();
        using var controller = LinuxSysfsHardwareController.Create(new AppSettings(), capture.FileSystem, Catalog(),
            powerProfiles: capture.PowerProfiles, readBytes: capture.ReadBytes);

        Assert.True(await controller.SetOperatingModeAsync(OperatingMode.Turbo));
        Assert.Equal("performance", capture.FileSystem.Peek("/sys/firmware/acpi/platform_profile")?.Trim());
        Assert.True(await controller.SetOperatingModeAsync(OperatingMode.Eco));
        Assert.Equal("low-power", capture.FileSystem.Peek("/sys/firmware/acpi/platform_profile")?.Trim());
        Assert.False(controller.PermissionHintRaised);
    }

    [Fact]
    public async Task RealCapture_WithoutTheUdevRule_FallsBackToTheDaemon()
    {
        var capture = Sample();
        capture.FileSystem.DenyWrite("/sys/firmware/acpi/platform_profile");
        var power = capture.PowerProfiles;
        using var controller = LinuxSysfsHardwareController.Create(new AppSettings(), capture.FileSystem, Catalog(),
            powerProfiles: power, readBytes: capture.ReadBytes);

        Assert.True(controller.Capabilities.ModeViaPowerProfiles);
        Assert.True(await controller.SetOperatingModeAsync(OperatingMode.Turbo));
        Assert.Equal("performance", power.GetActive());
    }

    [Fact]
    public async Task RealCapture_TemperaturesComeFromTheRightSensors()
    {
        var capture = Sample();
        using var controller = LinuxSysfsHardwareController.Create(new AppSettings(), capture.FileSystem, Catalog(),
            powerProfiles: capture.PowerProfiles, readBytes: capture.ReadBytes);

        var data = await controller.GetMonitorDataAsync();
        Assert.NotNull(data);
        Assert.Equal(57, data!.CpuTemperature); // k10temp Tctl 57.75 °C, truncated
        Assert.False(data.IsFanRpmMeasured);
    }

    [Fact]
    public void Sample_NvidiaIsReadFromTheRecording()
    {
        var capture = Sample();
        var gpu = new LinuxNvidiaGpu(capture.FileSystem, capture.Runner);

        Assert.True(gpu.IsAvailable);
        var sample = gpu.QueryNow();
        Assert.NotNull(sample);
        Assert.Equal("NVIDIA GeForce RTX 4070 Laptop GPU", sample!.Name);
        Assert.Equal(48, sample.TemperatureC);
    }

    [Fact]
    public void InAppCapture_LeavesOutTheNamesOfUsbAndBluetoothDevices()
    {
        // The rule of the script, in the capture the app writes itself: a USB or Bluetooth device carries the name
        // its owner gave it, so the name is left out and the ids stay, which is what the Linux backend recognises a
        // controller by. A name on another bus (I2C, i8042, the platform) is fixed by the hardware and is written.
        var fs = new InMemorySysfsFileSystem();
        fs.WithDirectory("/sys/class/hidraw/hidraw0");
        fs.WithFile("/sys/class/hidraw/hidraw0/device/uevent",
            "DRIVER=hid-generic\nHID_ID=0003:000004B3:0000A901\nHID_NAME=Zorblat Quimby Headset\n" +
            "HID_PHYS=usb-0000:00:14.0-6/input0\nHID_UNIQ=541505796617\nMODALIAS=hid:b0003g0001v000004B3p0000A901\n");
        fs.WithDirectory("/sys/class/hidraw/hidraw1");
        fs.WithFile("/sys/class/hidraw/hidraw1/device/uevent",
            "DRIVER=hid-generic\nHID_ID=0005:0000048D:0000C966\nHID_NAME=Xanadu Mythic Pad\n" +
            "HID_PHYS=aa:bb:cc:dd:ee:ff\nHID_UNIQ=\n");
        fs.WithDirectory("/sys/class/hidraw/hidraw2");
        fs.WithFile("/sys/class/hidraw/hidraw2/device/uevent",
            "DRIVER=i2c_hid_acpi\nHID_ID=0018:00000CF2:00005130\nHID_NAME=ENEK5130:00 0CF2:5130\n" +
            "HID_PHYS=i2c-ENEK5130:00\n");
        // The kernel writes HID_ID before HID_NAME, but the rule follows the bus, not the order of the lines.
        fs.WithDirectory("/sys/class/hidraw/hidraw3");
        fs.WithFile("/sys/class/hidraw/hidraw3/device/uevent",
            "HID_NAME=Quimby First\nDRIVER=hid-generic\nHID_ID=0003:0000373B:000012DA\n");
        fs.WithFile("/proc/bus/input/devices",
            "I: Bus=0011 Vendor=0001 Product=0001 Version=ab41\nN: Name=\"AT Translated Set 2 keyboard\"\n" +
            "P: Phys=isa0060/serio0/input0\nS: Sysfs=/devices/platform/i8042/serio0/input/input3\nU: Uniq=\n\n" +
            "I: Bus=0003 Vendor=04b3 Product=a901 Version=0111\nN: Name=\"Zorblat Quimby Headset\"\n" +
            "P: Phys=usb-0000:00:14.0-6/input0\nS: Sysfs=/devices/pci0000:00/usb1/1-6/input/input8\nU: Uniq=\n\n" +
            "I: Bus=0005 Vendor=048d Product=c966 Version=0000\nN: Name=\"Xanadu Mythic Pad\"\n" +
            "P: Phys=aa:bb:cc:dd:ee:ff\nS: Sysfs=/devices/pci0000:00/usb1/1-8/input/input9\nU: Uniq=aa:bb:cc:dd:ee:ff\n\n" +
            "I: Bus=0018 Vendor=04f3 Product=3215 Version=0100\nN: Name=\"ELAN0524:00 04F3:3215\"\n" +
            "P: Phys=i2c-ELAN0524:00\nS: Sysfs=...\nU: Uniq=\n\n" +
            "I: Bus=0019 Vendor=0000 Product=0000 Version=0000\nN: Name=\"Acer WMI hotkeys\"\n" +
            "P: Phys=\nS: Sysfs=...\nU: Uniq=\n");

        var text = new LinuxCaptureWriter(fs, new NoTools(), _ => null)
            .Capture(new DateTime(2026, 11, 21, 12, 0, 0, DateTimeKind.Utc));

        // The names a person chose are gone, whichever line they stood on and in whichever order the file had them.
        Assert.DoesNotContain("Zorblat", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Quimby", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Xanadu", text, StringComparison.Ordinal);
        Assert.Contains("| HID_NAME=<USB device, name left out>", text, StringComparison.Ordinal);
        Assert.Contains("| HID_NAME=<Bluetooth device, name left out>", text, StringComparison.Ordinal);
        Assert.Contains("| N: Name=\"<USB device, name left out>\"", text, StringComparison.Ordinal);
        Assert.Contains("| N: Name=\"<Bluetooth device, name left out>\"", text, StringComparison.Ordinal);

        // Everything the backend needs is still there.
        Assert.Contains("| HID_ID=0003:000004B3:0000A901", text, StringComparison.Ordinal);
        Assert.Contains("| HID_ID=0005:0000048D:0000C966", text, StringComparison.Ordinal);
        Assert.Contains("| I: Bus=0003 Vendor=04b3 Product=a901 Version=0111", text, StringComparison.Ordinal);
        Assert.Contains("| HID_NAME=ENEK5130:00 0CF2:5130", text, StringComparison.Ordinal);
        Assert.Contains("| N: Name=\"ELAN0524:00 04F3:3215\"", text, StringComparison.Ordinal);
        Assert.Contains("| N: Name=\"AT Translated Set 2 keyboard\"", text, StringComparison.Ordinal);
        Assert.Contains("| N: Name=\"Acer WMI hotkeys\"", text, StringComparison.Ordinal);

        // The lines that were already left out still are.
        Assert.DoesNotContain("HID_PHYS", text, StringComparison.Ordinal);
        Assert.DoesNotContain("HID_UNIQ", text, StringComparison.Ordinal);
        Assert.DoesNotContain("| U: Uniq=", text, StringComparison.Ordinal);
        Assert.DoesNotContain("| P: Phys=", text, StringComparison.Ordinal);
        Assert.DoesNotContain("541505796617", text, StringComparison.Ordinal);

        // And the replay reads a placeholder like any other line.
        var replay = LinuxCapture.Parse(text);
        Assert.Contains("HID_NAME=<Bluetooth device, name left out>",
            replay.FileSystem.ReadAllText("/sys/class/hidraw/hidraw1/device/uevent"), StringComparison.Ordinal);
        Assert.Contains("N: Name=\"<USB device, name left out>\"", replay.Info["input-devices"], StringComparison.Ordinal);
    }

    /// <summary>A machine that has none of the tools the capture runs, so the output holds the files and nothing else.</summary>
    private sealed class NoTools : ICommandRunner
    {
        public string? Find(string name) => null;

        public CommandResult Run(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout) => new(1, "", "");
    }

    [Fact]
    public void CaptureScript_RecordsTheCommandsExactlyAsTheAppRunsThem()
    {
        // The replay matches on the command line, so the script and the app must agree on every argument. A change to
        // either side that the other does not follow would make the replay answer "not in the capture".
        var script = File.ReadAllText(Path.Combine(RepoRoot(), "tools", "linux-capture", "nitrolite-capture.sh"));

        Assert.Contains("cmd busctl --system --json=short get-property $PP $PPP $PP ActiveProfile", script);
        Assert.Contains("cmd busctl --system --json=short get-property $PP $PPP $PP Profiles", script);
        Assert.Contains("cmd powerprofilesctl get", script);
        Assert.Contains("--query-gpu=name,temperature.gpu,utilization.gpu,memory.used,memory.total,clocks.gr,power.draw " +
                        "--format=csv,noheader,nounits", script);

        // And it never reads the files that name the unit rather than the model.
        Assert.DoesNotContain("product_serial", script);
        Assert.DoesNotContain("board_serial", script);
        Assert.DoesNotContain("product_uuid", script);
        Assert.DoesNotContain("serial_number", script.Replace("(serial_number is never read)", ""));
    }
}
