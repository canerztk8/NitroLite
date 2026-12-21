using System.Globalization;
using System.Management;

namespace NitroLite.Core;

/// <summary>
/// Reads the device serial number from <c>Win32_BIOS</c> and derives the Acer SNID using the same
/// conversion as Acer's SerialNumberDetectionTool. Cached after the first lookup and deliberately
/// excluded from logs and exported reports for privacy.
/// </summary>
public static class AcerSerialInfo
{
    private const string BiosSerialProperty = "SerialNumber";
    private const int MinAcerSerialLength = 20;
    private const int MaxAcerSerialLength = 22;

    private static readonly Lazy<(string Serial, string Snid)> Cached = new(ReadCore);

    public static string SerialNumber => Cached.Value.Serial;

    public static string Snid => Cached.Value.Snid;

    private static (string Serial, string Snid) ReadCore()
    {
        var serial = ReadBiosSerial();
        if (string.IsNullOrWhiteSpace(serial))
            return ("", "");

        var snid = ComputeSnid(serial);
        return (serial, snid);
    }

    private static string ReadBiosSerial()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT SerialNumber FROM Win32_BIOS");
            using var results = searcher.Get();
            foreach (ManagementBaseObject obj in results)
            {
                using (obj)
                {
                    var raw = obj[BiosSerialProperty]?.ToString()?.Trim();
                    if (IsPlaceholderSerial(raw))
                        continue;

                    return raw!;
                }
            }
        }
        catch
        {
            // Never throw from an informational lookup.
        }

        return "";
    }

    /// <summary>
    /// True when a BIOS serial value is blank, all zeroes, or one of the generic DMI placeholders that manufacturers
    /// leave in unprogrammed firmware.
    /// </summary>
    public static bool IsPlaceholderSerial(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return true;

        var trimmed = raw.Trim();
        if (AllZeroes(trimmed))
            return true;

        return string.Equals(trimmed, "To be filled by O.E.M.", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "Default string", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "System Serial Number", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "Not Specified", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "Not Applicable", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "None", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Derives Acer's numeric SNID from a 20- to 22-character alphanumeric Acer BIOS serial number. Returns an empty
    /// string when the serial is a placeholder or does not match Acer's expected structure so non-Acer serial numbers
    /// are never turned into a nonsensical SNID.
    /// </summary>
    public static string ComputeSnid(string? serial)
    {
        if (IsPlaceholderSerial(serial))
            return "";

        var trimmed = serial!.Trim();
        if (trimmed.Length is < MinAcerSerialLength or > MaxAcerSerialLength)
            return "";

        if (!AllAsciiAlphanumeric(trimmed))
            return "";

        var part1 = trimmed.AsSpan(10, 3);
        if (!AllAsciiDigits(part1))
            return "";

        if (!int.TryParse(trimmed.AsSpan(13, 5), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var mid))
            return "";

        var part3 = trimmed[18];
        if (!char.IsAsciiDigit(part3))
            return "";

        var c = char.ToUpperInvariant(trimmed[19]);
        var part4 = c switch
        {
            >= '0' and <= '9' => c - '0',
            >= 'A' and <= 'Z' => c - 'A' + 10,
            _ => -1
        };
        if (part4 < 0)
            return "";

        var part2 = mid.ToString(CultureInfo.InvariantCulture).PadLeft(6, '0');
        return string.Concat(part1, part2, part3.ToString(), part4.ToString(CultureInfo.InvariantCulture));
    }

    private static bool AllZeroes(ReadOnlySpan<char> span)
    {
        if (span.IsEmpty) return true;
        for (int i = 0; i < span.Length; i++)
        {
            if (span[i] != '0')
                return false;
        }

        return true;
    }

    private static bool AllAsciiAlphanumeric(ReadOnlySpan<char> span)
    {
        for (int i = 0; i < span.Length; i++)
        {
            if (!char.IsAsciiLetterOrDigit(span[i]))
                return false;
        }

        return true;
    }

    private static bool AllAsciiDigits(ReadOnlySpan<char> span)
    {
        for (int i = 0; i < span.Length; i++)
        {
            if (!char.IsAsciiDigit(span[i]))
                return false;
        }

        return true;
    }
}
