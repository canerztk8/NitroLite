using System.Management;

namespace NitroLite.Core.Hardware;

/// <summary>
/// Reads the machine identity out of SMBIOS through WMI.
/// <para>
/// Every query is isolated: a machine with a broken WMI repository, a locked-down namespace, or a firmware that
/// omits a property still gets a partial identity instead of an exception. Nothing here throws, and nothing here
/// writes. The probe is read-only by construction, which is why it is safe to run on startup for every user.
/// </para>
/// </summary>
public static class SmbiosProbe
{
    /// <summary>
    /// Reads the identity. Returns an empty <see cref="DeviceIdentity"/> when WMI answers nothing at all; callers
    /// check <see cref="DeviceIdentity.IsEmpty"/> rather than null.
    /// </summary>
    public static DeviceIdentity Read() => Read(WmiQuery);

    /// <summary>
    /// One WMI query as the probe consumes it: the rows of a class, each one a property bag. The app hands over
    /// <see cref="WmiQuery"/>; a test hands over canned rows with a serial number, a UUID and a user name in every
    /// class that carries one, and checks that none of it reaches the identity.
    /// </summary>
    internal delegate IReadOnlyList<IReadOnlyDictionary<string, object?>> SmbiosQuery(string select);

    /// <inheritdoc cref="Read()"/>
    internal static DeviceIdentity Read(SmbiosQuery query)
    {
        string manufacturer = "", model = "", family = "", board = "", biosVersion = "", biosVendor = "";
        string cpuManufacturer = "", cpuName = "";

        // Only the columns the identity is built from are asked for. Win32_BIOS.SerialNumber,
        // Win32_ComputerSystemProduct.UUID and Win32_ComputerSystem.UserName sit in the same classes and are left out
        // on purpose: the identity is pasted into a public bug report.
        try
        {
            foreach (var row in query("SELECT Manufacturer, Model, SystemFamily FROM Win32_ComputerSystem"))
            {
                manufacturer = ReadString(row, "Manufacturer");
                model = ReadString(row, "Model");
                family = ReadString(row, "SystemFamily");
                break;
            }
        }
        catch { }

        try
        {
            foreach (var row in query("SELECT Product FROM Win32_BaseBoard"))
            {
                board = ReadString(row, "Product");
                break;
            }
        }
        catch { }

        try
        {
            foreach (var row in query("SELECT Manufacturer, SMBIOSBIOSVersion FROM Win32_BIOS"))
            {
                biosVendor = ReadString(row, "Manufacturer");
                biosVersion = ReadString(row, "SMBIOSBIOSVersion");
                break;
            }
        }
        catch { }

        try
        {
            foreach (var row in query("SELECT Manufacturer, Name FROM Win32_Processor"))
            {
                cpuManufacturer = ReadString(row, "Manufacturer");
                cpuName = ReadString(row, "Name");
                break;
            }
        }
        catch { }

        var modelCode = DeviceIdentity.ExtractModelCode(model);
        // The firmware's own SystemFamily wins; the code table only fills a gap, because it can fall behind new
        // models while the firmware string is always current for the machine it ships on.
        if (string.IsNullOrWhiteSpace(family)) family = DeviceIdentity.DeriveFamily(modelCode);

        return new DeviceIdentity
        {
            Manufacturer = manufacturer,
            Model = model,
            ModelCode = modelCode,
            ModelFamily = family,
            BoardProduct = board,
            BiosVersion = DeviceIdentity.NormalizeBiosVersion(biosVersion),
            BiosVendor = biosVendor,
            CpuVendor = DeviceIdentity.ParseCpuVendor(cpuManufacturer),
            CpuName = cpuName,
            IsAcer = DeviceIdentity.IsAcerManufacturer(manufacturer)
        };
    }

    /// <summary>Runs the query for real and returns its first row, the only one the probe reads.</summary>
    private static IReadOnlyList<IReadOnlyDictionary<string, object?>> WmiQuery(string select)
    {
        using var searcher = new ManagementObjectSearcher(select);
        using var results = searcher.Get();
        foreach (ManagementObject o in results)
        {
            using (o)
            {
                var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (PropertyData property in o.Properties) row[property.Name] = property.Value;
                return new[] { row };
            }
        }

        return Array.Empty<IReadOnlyDictionary<string, object?>>();
    }

    /// <summary>
    /// Reads one property, tolerating a row that does not carry it. Older Windows builds omit SystemFamily, and a
    /// missing column is a gap in the row rather than a null value.
    /// </summary>
    private static string ReadString(IReadOnlyDictionary<string, object?> row, string property)
    {
        try
        {
            return row.TryGetValue(property, out var value) ? value?.ToString()?.Trim() ?? "" : "";
        }
        catch
        {
            return "";
        }
    }
}
