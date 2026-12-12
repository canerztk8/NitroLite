using System.Diagnostics;
using System.IO;
using NitroLite.Linux;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The two places where <c>tools/linux-capture/nitrolite-capture.sh</c> leaves a device name out, run on a small
/// sample under a POSIX shell. The script itself is never started: only its two awk programs are cut out of the
/// text, so a change that breaks the masking fails here instead of on the laptop of the next person who records
/// a capture. The shell part is skipped on a machine that has no shell with awk.
/// </summary>
public class LinuxCaptureScriptMaskingTests
{
    private static string Script => File.ReadAllText(
        Path.Combine(RepoRoot(), "tools", "linux-capture", "nitrolite-capture.sh"));

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NitroLite.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("NitroLite.sln was not found above the test folder.");
    }

    /// <summary>
    /// The lines between the <c>awk '</c> that follows <paramref name="marker"/> and the line that closes the
    /// program with <paramref name="closing"/>. Fails when the script no longer masks that place with an awk
    /// program.
    /// </summary>
    private static string AwkProgram(string[] lines, string marker, string closing)
    {
        var start = Array.FindIndex(lines, line => line.Trim() == marker);
        Assert.True(start >= 0, "the script no longer contains: " + marker);

        // The program starts within a few lines of the marker; an awk program further down belongs to another step.
        var open = Array.FindIndex(lines, start, Math.Min(lines.Length - start, 8), line => line.Trim() == "awk '");
        Assert.True(open > start, "the script no longer masks what follows '" + marker + "' with an awk program");

        var end = Array.FindIndex(lines, open + 1,
            line => line.TrimStart().StartsWith(closing, StringComparison.Ordinal));
        Assert.True(end > open, "the awk program that follows '" + marker + "' is not closed with " + closing);

        return string.Join('\n', lines.Skip(open + 1).Take(end - open - 1));
    }

    private static string RunAwk(string shell, string program, string sample)
    {
        var start = new ProcessStartInfo
        {
            FileName = shell,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        // Git for Windows can expose bash by absolute path without putting its sibling awk on PATH.
        if (OperatingSystem.IsWindows())
            start.Environment["PATH"] = Path.GetDirectoryName(shell) + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("awk '" + program + "'");

        using var process = Process.Start(start)!;
        process.StandardInput.Write(sample);
        process.StandardInput.Close();
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(30000), "the shell did not finish");
        Assert.True(process.ExitCode == 0, "awk did not run the program cut out of the script: " + error);
        return output.Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    [Fact]
    public void Script_MasksBothPlacesWithAnAwkProgram()
    {
        // Runs on every machine: it finds both programs, so the script cannot go back to writing the names.
        var lines = Script.Split('\n');
        var uevent = AwkProgram(lines, "emit \"@@ file $d/device/uevent\"", "' \"$d/device/uevent\"");
        var inputDevices = AwkProgram(lines, "emit \"@@ info input-devices\"", "' /proc/bus/input/devices");

        // USB and Bluetooth are told apart by the bus, and the name is replaced, not the whole line dropped.
        Assert.Contains("0003", uevent, StringComparison.Ordinal);
        Assert.Contains("0005", uevent, StringComparison.Ordinal);
        Assert.Contains("HID_NAME=", uevent, StringComparison.Ordinal);
        Assert.Contains("Bus=0003", inputDevices, StringComparison.Ordinal);
        Assert.Contains("Bus=0005", inputDevices, StringComparison.Ordinal);
        Assert.Contains("N: Name=", inputDevices, StringComparison.Ordinal);
    }

    [ShellFact]
    public void InputDevices_UsbAndBluetoothNamesAreLeftOut_AndEverythingElseIsWritten()
    {
        const string sample =
            "I: Bus=0011 Vendor=0001 Product=0001 Version=ab41\n" +
            "N: Name=\"AT Translated Set 2 keyboard\"\n" +
            "P: Phys=isa0060/serio0/input0\n" +
            "S: Sysfs=/devices/platform/i8042/serio0/input/input3\n" +
            "U: Uniq=\n" +
            "H: Handlers=sysrq kbd event3 leds\n\n" +
            "I: Bus=0003 Vendor=04b3 Product=a901 Version=0111\n" +
            "N: Name=\"Zorblat Quimby Headset\"\n" +
            "P: Phys=usb-0000:00:14.0-6/input0\n" +
            "U: Uniq=\n\n" +
            "I: Bus=0005 Vendor=048d Product=c966 Version=0000\n" +
            "N: Name=\"Xanadu Mythic Pad\"\n" +
            "P: Phys=aa:bb:cc:dd:ee:ff\n" +
            "U: Uniq=aa:bb:cc:dd:ee:ff\n\n" +
            "I: Bus=0018 Vendor=04f3 Product=3215 Version=0100\n" +
            "N: Name=\"ELAN0524:00 04F3:3215\"\n" +
            "P: Phys=i2c-ELAN0524:00\n\n" +
            "I: Bus=0019 Vendor=0000 Product=0000 Version=0000\n" +
            "N: Name=\"Acer WMI hotkeys\"\n";

        var output = RunAwk(CaptureShell.Find()!, AwkProgram(Script.Split('\n'),
            "emit \"@@ info input-devices\"", "' /proc/bus/input/devices"), sample);

        // The names a person chose are gone, and what is written instead is what the app's own capture writes.
        Assert.DoesNotContain("Zorblat", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Xanadu", output, StringComparison.Ordinal);
        Assert.Contains("N: Name=\"" + LinuxCaptureWriter.UsbDeviceNameLeftOut + "\"\n", output, StringComparison.Ordinal);
        Assert.Contains("N: Name=\"" + LinuxCaptureWriter.BluetoothDeviceNameLeftOut + "\"\n", output, StringComparison.Ordinal);

        // The bus and the ids stay, a name on another bus stays, and the two lines that were never written still
        // are not.
        Assert.Contains("I: Bus=0003 Vendor=04b3 Product=a901 Version=0111\n", output, StringComparison.Ordinal);
        Assert.Contains("I: Bus=0005 Vendor=048d Product=c966 Version=0000\n", output, StringComparison.Ordinal);
        Assert.Contains("N: Name=\"AT Translated Set 2 keyboard\"\n", output, StringComparison.Ordinal);
        Assert.Contains("N: Name=\"ELAN0524:00 04F3:3215\"\n", output, StringComparison.Ordinal);
        Assert.Contains("N: Name=\"Acer WMI hotkeys\"\n", output, StringComparison.Ordinal);
        Assert.Contains("H: Handlers=sysrq kbd event3 leds\n", output, StringComparison.Ordinal);
        Assert.DoesNotContain("U: Uniq=", output, StringComparison.Ordinal);
        Assert.DoesNotContain("P: Phys=", output, StringComparison.Ordinal);
    }

    [ShellFact]
    public void HidUevent_UsbAndBluetoothNamesAreLeftOut_ByBusNotByTheOrderOfTheLines()
    {
        var program = AwkProgram(Script.Split('\n'), "emit \"@@ file $d/device/uevent\"", "' \"$d/device/uevent\"");
        var shell = CaptureShell.Find()!;
        string usbLeftOut = "HID_NAME=" + LinuxCaptureWriter.UsbDeviceNameLeftOut + "\n";
        string bluetoothLeftOut = "HID_NAME=" + LinuxCaptureWriter.BluetoothDeviceNameLeftOut + "\n";

        // USB: the ids stay, the name a person chose goes, and the serial and the bus path are not written.
        var usb = RunAwk(shell, program,
            "DRIVER=hid-generic\nHID_ID=0003:000004B3:0000A901\nHID_NAME=Zorblat Quimby Headset\n" +
            "HID_PHYS=usb-0000:00:14.0-6/input0\nHID_UNIQ=541505796617\n" +
            "MODALIAS=hid:b0003g0001v000004B3p0000A901\n");
        Assert.Equal("DRIVER=hid-generic\nHID_ID=0003:000004B3:0000A901\n" + usbLeftOut, usb);

        var bluetooth = RunAwk(shell, program,
            "DRIVER=hid-generic\nHID_ID=0005:0000048D:0000C966\nHID_NAME=Xanadu Mythic Pad\nHID_PHYS=aa:bb:cc:dd:ee:ff\n");
        Assert.Equal("DRIVER=hid-generic\nHID_ID=0005:0000048D:0000C966\n" + bluetoothLeftOut, bluetooth);

        // I2C: the name is fixed by the hardware and stays, as in the app's own capture.
        var i2c = RunAwk(shell, program,
            "DRIVER=i2c_hid_acpi\nHID_ID=0018:00000CF2:00005130\nHID_NAME=ENEK5130:00 0CF2:5130\nHID_PHYS=i2c-ENEK5130:00\n");
        Assert.Equal("DRIVER=i2c_hid_acpi\nHID_ID=0018:00000CF2:00005130\nHID_NAME=ENEK5130:00 0CF2:5130\n", i2c);

        // The bus is read wherever it stands in the file, and a file without it keeps its name.
        var nameFirst = RunAwk(shell, program,
            "HID_NAME=Quimby First\nDRIVER=hid-generic\nHID_ID=0003:0000373B:000012DA\n");
        Assert.Equal(usbLeftOut + "DRIVER=hid-generic\nHID_ID=0003:0000373B:000012DA\n", nameFirst);
        var noId = RunAwk(shell, program, "DRIVER=hid-generic\nHID_NAME=No Id Device\nHID_UNIQ=\n");
        Assert.Equal("DRIVER=hid-generic\nHID_NAME=No Id Device\n", noId);
    }
}

/// <summary>
/// Finds a shell that can run the awk programs of the capture script: a <c>bash</c> that ships <c>awk</c> next to
/// it, as Git for Windows does. The <c>bash</c> of WSL is passed over on purpose: it would start a Linux machine.
/// </summary>
internal static class CaptureShell
{
    private static readonly Lazy<string?> Shell = new(Locate);

    public static string? Find() => Shell.Value;

    private static string? Locate()
    {
        if (OperatingSystem.IsWindows())
        {
            var candidates = new List<string>();
            foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "")
                         .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                candidates.Add(Path.Combine(folder.Trim('"'), "bash.exe"));
            }

            // Where Git for Windows keeps it when only Git\cmd is on PATH.
            foreach (var root in new[]
                     {
                         Environment.GetEnvironmentVariable("ProgramFiles"),
                         Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? "", "Programs")
                     })
            {
                if (string.IsNullOrEmpty(root)) continue;
                candidates.Add(Path.Combine(root, "Git", "usr", "bin", "bash.exe"));
            }

            return candidates.FirstOrDefault(candidate =>
                File.Exists(candidate) && File.Exists(Path.Combine(Path.GetDirectoryName(candidate)!, "awk.exe")));
        }

        foreach (var candidate in new[] { "/bin/bash", "/usr/bin/bash" })
        {
            if (File.Exists(candidate)) return candidate;
        }

        return null;
    }
}

/// <summary>Runs only when a shell with awk is installed; otherwise the test is skipped with a reason.</summary>
public sealed class ShellFactAttribute : FactAttribute
{
    public ShellFactAttribute()
    {
        if (CaptureShell.Find() == null)
            Skip = "No shell with awk on this machine; the capture script's masking is not run here.";
    }
}
