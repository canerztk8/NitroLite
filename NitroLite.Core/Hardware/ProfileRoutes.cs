namespace NitroLite.Core.Hardware;

/// <summary>Reads the routing facts a hardware controller needs out of the matched model profile.</summary>
public static class ProfileRoutes
{
    /// <summary>
    /// Whether the matched profile sends operating modes and telemetry over the direct-WMI helper. Null while the
    /// machine is not identified yet (the caller must not remember that answer); false when the table cannot be read.
    /// </summary>
    public static bool? TryReadModesAndTelemetryOverWmi(DeviceIdentity identity, Func<ProfileCatalog> loadCatalog)
    {
        if (identity.IsEmpty) return null;

        try
        {
            return loadCatalog().Match(identity).ModesAndTelemetryOverWmi;
        }
        catch (Exception ex)
        {
            AppLog.Warn("The profile table could not be read for the WMI mode and telemetry route", ex.Message);
            return false;
        }
    }
}
