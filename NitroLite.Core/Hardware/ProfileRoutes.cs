namespace NitroLite.Core.Hardware;

/// <summary>Reads the routing facts a hardware controller needs out of the matched model profile.</summary>
public static class ProfileRoutes
{
    // The verified exception is specific to this firmware. Retail SKU suffixes may
    // follow the base model in the capability cache key.
    public static bool UsesAn1661NativeModes(string? cacheKey)
    {
        if (cacheKey == null || !cacheKey.EndsWith("|1.53", StringComparison.Ordinal)) return false;
        var model = cacheKey[..cacheKey.IndexOf('|')];
        return model.Equals("AN16-61", StringComparison.OrdinalIgnoreCase) ||
            model.StartsWith("AN16-61-", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether the matched profile sends the operating mode through the keyboard controller (the NitroSense OPMODE HID
    /// frame): the profile declares it AND the machine's BIOS is exactly the one the frames were recovered on. Null while
    /// the machine is not identified yet (the caller must not remember that answer); false when the table cannot be read.
    /// </summary>
    public static bool? TryReadOperatingModeViaKeyboardController(DeviceIdentity identity, Func<ProfileCatalog> loadCatalog)
    {
        if (identity.IsEmpty) return null;

        try
        {
            var profile = loadCatalog().Match(identity);
            return profile.OperatingModeViaKeyboardController &&
                !string.IsNullOrWhiteSpace(profile.OperatingModeBiosVersion) &&
                string.Equals(profile.OperatingModeBiosVersion, identity.BiosVersion?.Trim(), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The profile table could not be read for the keyboard-controller mode route", ex.Message);
            return false;
        }
    }

    /// <summary>
    /// The embedded controller's mode capability measured on this model, or null when none was, when the machine is not
    /// identified yet or when the table cannot be read. Null is the strict side: only a confirmed write counts then.
    /// </summary>
    public static byte? VerifiedEcModeCapability(DeviceIdentity identity, Func<ProfileCatalog> loadCatalog)
    {
        if (identity.IsEmpty) return null;

        try
        {
            return loadCatalog().Match(identity).OperatingModeEcCapability;
        }
        catch (Exception ex)
        {
            AppLog.Warn("The profile table could not be read for the measured mode capability", ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Whether the matched profile sends operating modes and telemetry over the direct-WMI helper. Null while the
    /// machine is not identified yet (the caller must not remember that answer); false when the table cannot be read.
    /// </summary>
    public static bool? TryReadModesAndTelemetryOverWmi(DeviceIdentity identity, Func<ProfileCatalog> loadCatalog)
    {
        if (identity.IsEmpty) return null;

        try
        {
            var profile = loadCatalog().Match(identity);
            return profile.ModesAndTelemetryOverWmi && (profile.WmiRouteBiosVersion == null ||
                string.Equals(profile.WmiRouteBiosVersion, identity.BiosVersion, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            AppLog.Warn("The profile table could not be read for the WMI mode and telemetry route", ex.Message);
            return false;
        }
    }
}
