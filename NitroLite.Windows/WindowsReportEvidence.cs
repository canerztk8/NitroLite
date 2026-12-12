using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Text;
using Microsoft.Win32;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Windows.Core.Hardware;

namespace NitroLite.Windows;

/// <summary>On-demand, local desktop export. Each slow provider has at most one outstanding call.</summary>
internal sealed class WindowsReportEvidence
{
    private sealed class Section(string title, Func<string> read)
    {
        private readonly object _gate = new();
        private Task<string>? _active;

        public async Task<string> CollectAsync()
        {
            Task<string> pending;
            lock (_gate)
            {
                if (_active == null || _active.IsCompleted)
                    _active = Task.Run(() =>
                    {
                        try { return read(); }
                        catch (Exception ex) { return $"Unavailable (0x{ex.HResult:X8})"; }
                    });
                pending = _active;
            }
            var header = $"\n[{title}]\n";
            try { return header + await pending.WaitAsync(TimeSpan.FromSeconds(7)).ConfigureAwait(false) + "\n"; }
            catch (TimeoutException) { return header + "Timed out after 7 seconds\n"; }
        }
    }

    private readonly Section[] _sections =
    [
        new("ACPI hardware IDs and bound drivers", Acpi),
        new("Acer driver packages", Drivers),
        new("Acer service binaries", ServiceVersions),
        new("Acer WMI method schemas", Schemas),
        new("Power plan", CpuPowerService.DescribePowerPlan),
        new("NitroLite application errors and hangs, last 14 days", Crashes),
        new("HID inventory refresh", () => $"Collections = {UsbHidInventory.Refresh().Count}")
    ];

    public async Task<string> CollectAsync() =>
        string.Concat(await Task.WhenAll(_sections.Select(s => s.CollectAsync())).ConfigureAwait(false));

    internal static bool IsAcpiModel(string id) =>
        id.Length is >= 4 and <= 16 && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static string Acpi()
    {
        using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\ACPI");
        if (root == null) return "ACPI enumeration unavailable";
        var lines = new StringBuilder("Model | instances | driver version | driver date | configuration flags\n");
        foreach (var id in root.GetSubKeyNames().Where(IsAcpiModel).Order(StringComparer.Ordinal).Take(256))
        {
            try
            {
                using var model = root.OpenSubKey(id);
                if (model == null) continue;
                var variants = new HashSet<string>(StringComparer.Ordinal);
                foreach (var instanceName in model.GetSubKeyNames().Take(64))
                {
                    using var instance = model.OpenSubKey(instanceName);
                    string? version = null, date = null;
                    if (instance?.GetValue("Driver") is string key && key.Length == 43 &&
                        key[38] == '\\' && Guid.TryParseExact(key[..38], "B", out _) && key[39..].All(char.IsAsciiDigit))
                    {
                        using var driver = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + key);
                        version = driver?.GetValue("DriverVersion") as string;
                        date = driver?.GetValue("DriverDate") as string;
                    }
                    var flags = instance?.GetValue("ConfigFlags") is int f ? $"0x{f:X8}" : "-";
                    variants.Add($"{Number(version)} | {Number(date)} | {flags}");
                }
                lines.AppendLine($@"ACPI\{id} | {model.SubKeyCount} | {string.Join(" / ", variants)}");
            }
            catch (Exception ex) { lines.AppendLine($@"ACPI\{id} unavailable 0x{ex.HResult:X8}"); }
        }
        return lines.ToString();
    }

    private static string Number(string? value) =>
        value is { Length: > 0 and <= 32 } && value.All(c => char.IsAsciiDigit(c) || c is '.' or '/' or '-') ? value : "-";

    private static string Label(string? value) =>
        value is { Length: > 0 and <= 100 } && value.All(c => char.IsAsciiLetterOrDigit(c) || " -_().+".Contains(c)) ? value : "-";

    private static ManagementObjectSearcher Query(string query) =>
        new(@"root\cimv2", query, new System.Management.EnumerationOptions { ReturnImmediately = true, Rewindable = false, Timeout = TimeSpan.FromSeconds(4) });

    private static string Drivers()
    {
        using var searcher = Query("SELECT DeviceName,DriverProviderName,DriverVersion,DriverDate,DeviceClass,InfName,IsSigned FROM Win32_PnPSignedDriver WHERE DriverProviderName LIKE '%Acer%' OR DeviceName LIKE '%Acer%' OR DeviceName LIKE '%NitroSense%' OR DeviceName LIKE '%PredatorSense%'");
        using var rows = searcher.Get();
        var output = new SortedSet<string>(StringComparer.Ordinal);
        foreach (ManagementObject row in rows)
        {
            using (row)
            {
                string Field(string key) => Label(row[key] as string);
                var stamp = row["DriverDate"] as string;
                string date = stamp?.Length >= 8 ? Number(stamp[..8]) : "-";
                output.Add($"{Field("DeviceClass")} | {Field("DeviceName")} | {Field("DriverProviderName")} | {Number(row["DriverVersion"] as string)} | {date} | {Field("InfName")} | signed={row["IsSigned"] as bool?}");
                if (output.Count == 96) break;
            }
        }
        return output.Count == 0 ? "No matching driver packages" :
            "Class | device | provider | version | date (YYYYMMDD) | INF | signature\n" + string.Join("\n", output);
    }

    internal static string? LocalServiceFile(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        command = command.Trim();
        int end = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (end < 0) return null;
        var path = command[..(end + 4)].TrimStart('"');
        if (path.Length < 4 || path[1] != ':' || path[2] != '\\' || path[3..].Contains(':')) return null;
        path = Path.GetFullPath(path);
        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
                                      Environment.SpecialFolder.Windows, Environment.SpecialFolder.CommonApplicationData })
        {
            var root = Environment.GetFolderPath(folder);
            if (root.Length > 0 && path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) return path;
        }
        return null;
    }

    private static string ServiceVersions()
    {
        var sb = new StringBuilder();
        foreach (var service in HardwareReport.AcerServiceNames)
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + service);
                if (key == null) continue;
                var path = LocalServiceFile(key.GetValue("ImagePath") as string);
                if (path == null || !File.Exists(path)) { sb.AppendLine($"{service} version unavailable"); continue; }
                var v = FileVersionInfo.GetVersionInfo(path);
                sb.AppendLine($"{service} file={v.FileMajorPart}.{v.FileMinorPart}.{v.FileBuildPart}.{v.FilePrivatePart} product={v.ProductMajorPart}.{v.ProductMinorPart}.{v.ProductBuildPart}.{v.ProductPrivatePart} delayed={key.GetValue("DelayedAutoStart") is 1}");
            }
            catch (Exception ex) { sb.AppendLine($"{service} unavailable 0x{ex.HResult:X8}"); }
        }
        return sb.Length == 0 ? "No matching services" : sb.ToString();
    }

    private static string Schemas()
    {
        var sb = new StringBuilder();
        using var searcher = new ManagementObjectSearcher(@"root\WMI",
            "SELECT * FROM meta_class WHERE __CLASS LIKE 'Acer%' OR __CLASS = 'APGeAction'");
        using var classes = searcher.Get();
        int count = 0;
        foreach (ManagementClass cls in classes)
        {
            using (cls)
            {
                var name = Label(cls.ClassPath.ClassName);
                sb.AppendLine(name);
                try
                {
                    foreach (MethodData method in cls.Methods)
                    {
                        if (++count > 300) return sb.AppendLine("More methods omitted").ToString();
                        sb.AppendLine("  " + AcerWmiProbe.DescribeMethod(method));
                    }
                }
                catch (Exception ex) { sb.AppendLine($"  Metadata unavailable 0x{ex.HResult:X8}"); }
            }
        }
        return sb.Length == 0 ? "No matching WMI classes" : sb.ToString();
    }

    internal static string? CrashFields(int id, string[] fields)
    {
        // Never copy messages, stacks, paths, report IDs or arbitrary insertion strings.
        string At(int i) => i < fields.Length ? fields[i] ?? "" : "";
        static bool App(string s) => s.Equals("NitroLite.exe", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("NitroLite.Desktop.exe", StringComparison.OrdinalIgnoreCase);
        if (id == 1026)
        {
            var first = At(0).Split('\n', 2)[0].Trim();
            if (!App(first[(first.IndexOf(':') + 1)..].Trim())) return null;
            return ".NET Runtime exception";
        }
        if (id == 1001)
        {
            if (!App(At(5))) return null;
            return $"Windows Error Reporting version={Number(At(6))}";
        }
        if (!App(At(0))) return null;
        if (id == 1002) return $"Application hang version={Number(At(1))}";
        if (id != 1000) return null;
        static string Hex(string value) => value.Length is > 0 and <= 16 && value.All(char.IsAsciiHexDigit) ? value : "-";
        return $"Application error version={Number(At(1))} module={Label(At(3))} moduleVersion={Number(At(4))} code={Hex(At(6))} offset={Hex(At(7))}";
    }

    private static string Crashes()
    {
        var since = ManagementDateTimeConverter.ToDmtfDateTime(DateTime.UtcNow.AddDays(-14));
        using var searcher = Query($"SELECT EventCode,TimeGenerated,InsertionStrings FROM Win32_NTLogEvent WHERE Logfile='Application' AND TimeGenerated >= '{since}' AND ((SourceName='Application Error' AND EventCode=1000) OR (SourceName='Application Hang' AND EventCode=1002) OR (SourceName='.NET Runtime' AND EventCode=1026) OR (SourceName='Windows Error Reporting' AND EventCode=1001))");
        using var rows = searcher.Get();
        var output = new List<string>();
        foreach (ManagementObject row in rows)
        {
            using (row)
            {
                if (row["InsertionStrings"] is not string[] values) continue;
                var id = Convert.ToInt32(row["EventCode"], CultureInfo.InvariantCulture);
                var description = CrashFields(id, values);
                if (description == null) continue;
                var utc = ManagementDateTimeConverter.ToDateTime((string)row["TimeGenerated"]).ToUniversalTime();
                output.Add($"{utc:O} event={id} {description}");
            }
        }
        return output.Count == 0 ? "No matching NitroLite events" :
            $"Matched {output.Count}, newest 30\n" + string.Join("\n", output.OrderDescending(StringComparer.Ordinal).Take(30));
    }
}
