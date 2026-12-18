namespace NitroLite.Core.Hardware;

/// <summary>
/// A backend that may start an elevated helper for any hardware call, and can be told not to.
/// </summary>
/// <remarks>
/// The window's start-up (recoveries, first reads, the restore of the chosen mode) must never raise a UAC prompt on
/// its own: the prompt is on the secure desktop, dims the screen and waits for an answer to a question nobody asked.
/// Start-up turns the switch off while it runs and back on before the first control is released, so the writes the
/// user asks for can still prompt, once, at the moment they ask.
/// </remarks>
public interface IElevationControl
{
    /// <summary>True when a hardware call may start the elevated helper.</summary>
    bool AllowElevation { get; set; }
}
