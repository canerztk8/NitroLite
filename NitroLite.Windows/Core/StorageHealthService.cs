using System.IO;
using System.Management;
using System.Text.RegularExpressions;
using NitroLite.Windows.Core.Hardware;

namespace NitroLite.Core;

public class StorageDriveInfo
{
    public int DiskNumber { get; set; }
    public string Model { get; set; } = "";
    public string DriveLetter { get; set; } = "";
    public string Firmware { get; set; } = "";
    public string BusType { get; set; } = "NVMe";
    public double TotalCapacityGB { get; set; }
    public double UsedCapacityGB { get; set; }
    public double FreeCapacityGB { get; set; }
    public double UsedPercent { get; set; }
    // MSFT_PhysicalDisk.HealthStatus: 0 = Healthy, 1 = Warning, 2 = Unhealthy, 5 = Unknown
    public const int HealthUnknown = 5;
    public int HealthStatus { get; set; }
    public string HealthDesc { get; set; } = Loc.T("Sağlıklı (Nominal)");
    public int EstHealthPercent { get; set; } = 100;
    public int? Temperature { get; set; }
    public StorageTemperatureSource TemperatureSource { get; set; }
}

/// <summary>Where <see cref="StorageDriveInfo.Temperature"/> came from.</summary>
public enum StorageTemperatureSource
{
    None,
    /// <summary><c>MSFT_StorageReliabilityCounter.Temperature</c>.</summary>
    Wmi,
    /// <summary><c>IOCTL_STORAGE_QUERY_PROPERTY</c> device/adapter temperature on <c>\\.\PhysicalDriveN</c>.</summary>
    Ioctl,
}

public class StorageHealthService
{
    /// <summary>At most this many drives are probed with the IOCTL per read, so a machine with a disk shelf stays quick.</summary>
    internal const int MaxTemperatureProbes = 16;

    /// <summary>Physical drive numbers above this are not probed: the number came from somewhere it should not have.</summary>
    internal const int MaxProbedDiskNumber = 63;

    /// <summary>
    /// How long one WMI enumeration step may wait. The storage provider answers by asking each device, and a bad USB
    /// bridge or a wedged NVMe can keep that call open indefinitely; with this limit the enumeration throws, the
    /// surrounding catch keeps every drive already read, and the page shows those instead of hanging.
    /// </summary>
    internal static readonly TimeSpan WmiQueryTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Options for every query in this class: semisynchronous, each step bounded by <see cref="WmiQueryTimeout"/>.</summary>
    private static System.Management.EnumerationOptions QueryOptions() =>
        new() { ReturnImmediately = true, Timeout = WmiQueryTimeout };

    private readonly Func<int, int?> _temperatureProbe;

    public StorageHealthService()
        : this(StorageTemperatureIoctl.QueryCelsius)
    {
    }

    /// <summary>The seam for tests: <paramref name="temperatureProbe"/> maps a physical disk number to °C or null.</summary>
    internal StorageHealthService(Func<int, int?> temperatureProbe)
    {
        _temperatureProbe = temperatureProbe;
    }

    /// <summary>
    /// The WMI reading when it is a real temperature, otherwise the IOCTL reading; null when neither is.
    /// </summary>
    /// <remarks>
    /// <c>MSFT_StorageReliabilityCounter.Temperature</c> is 0 when the storage driver does not fill it in (common on
    /// NVMe behind vendor and RST/VMD drivers), so 0 means "absent", not "0 °C". The probe is only called when the WMI
    /// value is unusable.
    /// </remarks>
    internal static (int? Celsius, StorageTemperatureSource Source) PreferTemperature(int? wmiCelsius, Func<int?> ioctlProbe)
    {
        if (wmiCelsius is int wmi && IsPlausibleWmiTemperature(wmi))
        {
            return (wmi, StorageTemperatureSource.Wmi);
        }

        int? probed;
        try
        {
            probed = ioctlProbe();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or System.ComponentModel.Win32Exception)
        {
            probed = null;
        }

        return probed is int celsius && StorageTemperatureIoctl.IsPlausible(celsius) && celsius != 0
            ? (celsius, StorageTemperatureSource.Ioctl)
            : (null, StorageTemperatureSource.None);
    }

    private static bool IsPlausibleWmiTemperature(int celsius) => celsius is > 0 and < 120;

    /// <summary>
    /// Fills in the drives whose WMI temperature is missing from the IOCTL, keyed by the physical disk number the WMI
    /// read already identified the drive by (MSFT_PhysicalDisk.DeviceId / Win32_DiskDrive.Index = PhysicalDriveN).
    /// </summary>
    internal void ApplyTemperatureFallback(IEnumerable<StorageDriveInfo> drives)
    {
        int probes = 0;
        foreach (var drive in drives)
        {
            int number = drive.DiskNumber;
            bool mayProbe = probes < MaxTemperatureProbes && number is >= 0 and <= MaxProbedDiskNumber;
            var (celsius, source) = PreferTemperature(drive.Temperature, () =>
            {
                if (!mayProbe) return null;
                probes++;
                return _temperatureProbe(number);
            });
            drive.Temperature = celsius;
            drive.TemperatureSource = source;
        }
    }

    private const string StorageScope = @"root\Microsoft\Windows\Storage";
    private const string CimScope = @"root\cimv2";

    private static double ToGb(long bytes) => Math.Round(bytes / (1024.0 * 1024.0 * 1024.0), 1);

    /// <summary>The number in a WMI device id: handles "0", "1", "PHYSICALDRIVE0", etc.</summary>
    private static bool TryDiskNumber(string? deviceId, out int number)
    {
        number = 0;
        if (string.IsNullOrEmpty(deviceId)) return false;
        var match = Regex.Match(deviceId, @"\d+");
        return match.Success && int.TryParse(match.Value, out number);
    }

    /// <summary>One drive with its sizes filled in and its health unknown, which is all the fallbacks can say.</summary>
    private static StorageDriveInfo Describe(
        int diskNumber, string model, string letters, string busType, long totalBytes, long usedBytes, long freeBytes)
    {
        double totalGB = ToGb(totalBytes);
        double usedGB = ToGb(usedBytes);
        return new StorageDriveInfo
        {
            DiskNumber = diskNumber,
            Model = model,
            DriveLetter = letters,
            BusType = busType,
            TotalCapacityGB = totalGB,
            UsedCapacityGB = usedGB,
            FreeCapacityGB = ToGb(freeBytes),
            UsedPercent = totalGB > 0 ? Math.Round((usedGB / totalGB) * 100.0, 1) : 0,
            HealthStatus = StorageDriveInfo.HealthUnknown,
            HealthDesc = Loc.T("Bilinmiyor (Sağlık verisi okunamadı)"),
            EstHealthPercent = -1
        };
    }

    /// <summary>Partition letters by disk number, from MSFT_Partition or, when that answers nothing, the CIM association.</summary>
    private static Dictionary<int, List<string>> ReadPartitionLetters()
    {
        var map = new Dictionary<int, List<string>>();
        void Add(int disk, string letter)
        {
            if (!map.TryGetValue(disk, out var letters)) map[disk] = letters = new List<string>();
            if (!letters.Contains(letter)) letters.Add(letter);
        }

        try
        {
            foreach (var part in WmiRows.Query(
                         StorageScope,
                         "SELECT DiskNumber, DriveLetter FROM MSFT_Partition WHERE DriveLetter IS NOT NULL", QueryOptions()))
            {
                if (part["DiskNumber"] == null || part["DriveLetter"] == null) continue;

                int diskNum = Convert.ToInt32(part["DiskNumber"]);
                char letter = '\0';
                if (part["DriveLetter"] is char c) letter = c;
                else if (part["DriveLetter"] is string s && s.Length > 0) letter = s[0];
                else
                {
                    try { letter = Convert.ToChar(part["DriveLetter"]); } catch { }
                }

                if (char.IsLetter(letter)) Add(diskNum, char.ToUpperInvariant(letter).ToString());
            }
        }
        catch { }

        // Secondary partition mapping via Win32_LogicalDiskToPartition if MSFT_Partition had no results
        if (map.Count > 0) return map;
        try
        {
            foreach (var rel in WmiRows.Query(
                         CimScope, "SELECT Antecedent, Dependent FROM Win32_LogicalDiskToPartition", QueryOptions()))
            {
                string? ant = rel["Antecedent"]?.ToString();
                string? dep = rel["Dependent"]?.ToString();
                if (string.IsNullOrEmpty(ant) || string.IsNullOrEmpty(dep)) continue;

                var diskMatch = Regex.Match(ant, @"Disk #(\d+)");
                var letterMatch = Regex.Match(dep, @"DeviceID=""([A-Za-z]):""");
                if (diskMatch.Success && letterMatch.Success && int.TryParse(diskMatch.Groups[1].Value, out int disk))
                    Add(disk, letterMatch.Groups[1].Value.ToUpperInvariant());
            }
        }
        catch { }

        return map;
    }

    public List<StorageDriveInfo> GetDrives()
    {
        var list = new List<StorageDriveInfo>();

        try
        {
            var partitionLetters = ReadPartitionLetters();

            // Storage Reliability Counters carry the genuine SMART wear percentage
            var wearMap = new Dictionary<int, int>();
            var tempMap = new Dictionary<int, int>();
            try
            {
                foreach (var rel in WmiRows.Query(
                             StorageScope,
                             "SELECT DeviceId, Wear, Temperature FROM MSFT_StorageReliabilityCounter", QueryOptions()))
                {
                    if (!TryDiskNumber(rel["DeviceId"]?.ToString(), out int id)) continue;

                    if (rel["Wear"] != null) wearMap[id] = Convert.ToInt32(rel["Wear"]);
                    if (rel["Temperature"] != null)
                    {
                        int t = Convert.ToInt32(rel["Temperature"]);
                        if (IsPlausibleWmiTemperature(t)) tempMap[id] = t;
                    }
                }
            }
            catch { }

            foreach (var disk in WmiRows.Query(StorageScope, "SELECT * FROM MSFT_PhysicalDisk", QueryOptions()))
            {
                try
                {
                    TryDiskNumber(disk["DeviceId"]?.ToString(), out int diskNum);
                    string friendlyName = disk["FriendlyName"]?.ToString() ?? "NVMe SSD";
                    string firmware = disk["FirmwareVersion"]?.ToString() ?? "";
                    int health = Convert.ToInt32(disk["HealthStatus"] ?? StorageDriveInfo.HealthUnknown);
                    long sizeBytes = Convert.ToInt64(disk["Size"] ?? 0);
                    int busType = Convert.ToInt32(disk["BusType"] ?? 0);

                    long mountedTotalBytes = 0;
                    long mountedUsedBytes = 0;
                    long mountedFreeBytes = 0;
                    var resolvedLetters = new List<string>();
                    if (partitionLetters.TryGetValue(diskNum, out var mappedLetters))
                    {
                        foreach (var letter in mappedLetters)
                        {
                            try
                            {
                                var di = new DriveInfo(letter);
                                if (!di.IsReady) continue;
                                mountedTotalBytes += di.TotalSize;
                                mountedFreeBytes += di.AvailableFreeSpace;
                                mountedUsedBytes += Math.Max(0, di.TotalSize - di.AvailableFreeSpace);
                                resolvedLetters.Add(letter);
                            }
                            catch { }
                        }
                    }

                    // Physical size is the authoritative total capacity of the drive. An unpartitioned or unmounted
                    // drive has nothing used, so all of it is free: reporting 0 free made an empty disk look full.
                    long totalBytes = sizeBytes > 0 ? sizeBytes : mountedTotalBytes;
                    bool mounted = resolvedLetters.Count > 0;
                    var drive = Describe(
                        diskNum, friendlyName, string.Join(", ", resolvedLetters),
                        busType == 17 ? "NVMe" : (busType == 11 ? "SATA SSD" : "SSD"),
                        totalBytes, mounted ? mountedUsedBytes : 0, mounted ? mountedFreeBytes : totalBytes);

                    // Without a readable wear counter (it needs admin) the percentage stays unknown (-1), whatever the
                    // status says: Windows reports a status, not a wear figure, and inventing 100 / 70 / 30 % made a
                    // guess look like a measurement. The status text below carries the real information.
                    int estHealth = wearMap.TryGetValue(diskNum, out int wear) && wear is >= 0 and <= 100 ? 100 - wear : -1;

                    int? driveTemp = null;
                    if (tempMap.TryGetValue(diskNum, out int measuredTemp))
                    {
                        driveTemp = measuredTemp;
                    }
                    else
                    {
                        // Some storage providers expose counters only through the disk association.
                        try
                        {
                            using var counters = disk.GetRelated("MSFT_StorageReliabilityCounter",
                                "MSFT_PhysicalDiskToStorageReliabilityCounter", null, null, null, null, false, QueryOptions());
                            foreach (ManagementObject counter in counters)
                            {
                                using (counter)
                                {
                                    int value = Convert.ToInt32(counter["Temperature"]);
                                    if (!IsPlausibleWmiTemperature(value)) continue;
                                    driveTemp = value;
                                    break;
                                }
                            }
                        }
                        catch (ManagementException) { }
                        catch (UnauthorizedAccessException) { }
                        catch (InvalidOperationException) { } // Provider returned a disk without an instance path.
                        catch (System.Runtime.InteropServices.COMException) { }
                    }

                    drive.Firmware = firmware;
                    drive.HealthStatus = health;
                    drive.HealthDesc = health switch
                    {
                        0 => estHealth >= 90 ? Loc.T("Sağlıklı (Nominal)") : Loc.T("Sağlıklı (Kondisyon İyi)"),
                        1 => Loc.T("Uyarı (Sürücü Kontrolü Gerekli)"),
                        2 => Loc.T("Kritik (Acil Yedekleme Önerilir)"),
                        _ => Loc.T("Bilinmiyor (Sürücü sağlık durumu bildirmiyor)")
                    };
                    drive.EstHealthPercent = estHealth;
                    drive.Temperature = driveTemp;
                    list.Add(drive);
                }
                catch { }
            }
        }
        catch { }

        // Secondary fallback via Win32_DiskDrive from root\cimv2 if MSFT_PhysicalDisk returned nothing
        if (list.Count == 0)
        {
            try
            {
                foreach (var disk in WmiRows.Query(
                             CimScope, "SELECT Index, Model, InterfaceType, Size FROM Win32_DiskDrive", QueryOptions()))
                {
                    try
                    {
                        int index = Convert.ToInt32(disk["Index"] ?? 0);
                        string model = disk["Model"]?.ToString() ?? $"Disk {index}";
                        long sizeBytes = Convert.ToInt64(disk["Size"] ?? 0);
                        // Win32_DiskDrive reports the interface, not the media type: map it instead of
                        // claiming every disk is NVMe.
                        string interfaceType = disk["InterfaceType"]?.ToString() ?? string.Empty;
                        string busType = interfaceType.ToUpperInvariant() switch
                        {
                            "SCSI" or "IDE" => "SATA",
                            "USB" => "USB",
                            "1394" => "FireWire",
                            _ => "Bilinmiyor"
                        };

                        // Dynamically map partition letters for this index
                        var resolvedLetters = new List<string>();
                        long mountedUsed = 0;
                        long mountedFree = 0;
                        try
                        {
                            foreach (var part in WmiRows.Query(
                                         CimScope,
                                         $"ASSOCIATORS OF {{Win32_DiskDrive.DeviceID='\\\\.\\\\PHYSICALDRIVE{index}'}} WHERE AssocClass = Win32_DiskDriveToDiskPartition", QueryOptions()))
                            {
                                string? partId = part["DeviceID"]?.ToString();
                                if (string.IsNullOrEmpty(partId)) continue;

                                foreach (var logDisk in WmiRows.Query(
                                             CimScope,
                                             $"ASSOCIATORS OF {{Win32_DiskPartition.DeviceID='{partId}'}} WHERE AssocClass = Win32_LogicalDiskToPartition", QueryOptions()))
                                {
                                    string? devId = logDisk["DeviceID"]?.ToString();
                                    if (string.IsNullOrEmpty(devId) || devId.Length < 2 || !char.IsLetter(devId[0])) continue;

                                    string let = devId.Substring(0, 1).ToUpperInvariant();
                                    var di = new DriveInfo(let);
                                    if (!di.IsReady) continue;
                                    mountedFree += di.AvailableFreeSpace;
                                    mountedUsed += Math.Max(0, di.TotalSize - di.AvailableFreeSpace);
                                    if (!resolvedLetters.Contains(let)) resolvedLetters.Add(let);
                                }
                            }
                        }
                        catch { }

                        list.Add(Describe(
                            index, model, string.Join(", ", resolvedLetters), busType,
                            sizeBytes > 0 ? sizeBytes : mountedUsed + mountedFree, mountedUsed, mountedFree));
                    }
                    catch { }
                }
            }
            catch { }
        }

        // Every entry so far carries a real physical disk number, so the IOCTL can fill in what WMI left blank. This runs
        // before the drive-letter fallback below on purpose: that one numbers volumes 0, 1, 2…, which are not
        // PhysicalDriveN, and probing them would put one disk's temperature on another.
        ApplyTemperatureFallback(list);

        // Final fallback if WMI fails completely: query local fixed drives
        if (list.Count == 0)
        {
            int index = 0;
            foreach (var di in DriveInfo.GetDrives())
            {
                if (di.DriveType != DriveType.Fixed || !di.IsReady) continue;

                string driveLetter = di.Name.Replace(":\\", "").Replace(":", "").Trim();
                list.Add(Describe(
                    index++, Loc.T($"Sabit Sürücü ({driveLetter}:)"), driveLetter, "Bilinmiyor",
                    di.TotalSize, Math.Max(0, di.TotalSize - di.AvailableFreeSpace), di.AvailableFreeSpace));
            }
        }

        // Ensure list is strictly ordered by DiskNumber
        return list.OrderBy(d => d.DiskNumber).ToList();
    }
}
