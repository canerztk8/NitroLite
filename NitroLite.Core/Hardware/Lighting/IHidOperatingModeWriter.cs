namespace NitroLite.Core.Hardware.Lighting;

/// <summary>
/// A keyboard controller that can also carry the operating mode, as the NitroSense "OPMODE" feature report. Kept apart
/// from <see cref="IHidLightingWriter"/> so a writer that only knows lighting cannot be handed a mode by mistake.
/// </summary>
public interface IHidOperatingModeWriter
{
    /// <summary>
    /// Sends the one frame for <paramref name="mode"/>. Returns false with a reason, never throws on a device error, and
    /// never sends anything for a mode that has no frame. Serialised with the lighting writes on the same handle.
    /// </summary>
    bool TryWriteOperatingMode(OperatingMode mode, out string? error);

    /// <summary>
    /// The controller this frame goes to, for the log, e.g. <c>0x1025:0x174B page 0xFF00 usage 0x02</c>. Defaults to the
    /// type name so a test fake needs no description of its own.
    /// </summary>
    string Description => GetType().Name;
}
