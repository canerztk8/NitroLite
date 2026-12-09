namespace NitroLite.Core.Hardware.Lighting;

/// <summary>
/// The rule that decides which HID collection may receive the NitroSense operating-mode report, and the report id that
/// makes a collection a candidate in the first place.
/// </summary>
/// <remarks>
/// <para>
/// On the 2025 boards the mode does not live behind one hardcoded controller. Acer's own lighting service
/// (<c>AcerECKeyboardController.dll</c> 5.2.84) builds the report <c>A4 41..48</c> bytes long, pads it to the feature
/// report length the device declares and sends it to <em>every</em> lighting device it enumerated — it never names a
/// VID or PID in code. That is why a machine can answer the mode key and NitroSense while a write to the one ENE
/// controller changes only the colours: the collection that carries the mode is another one.
/// </para>
/// <para>
/// So the rule here is mechanical rather than a model table. A collection is a candidate when its usage page is
/// vendor-defined (never the keyboard's own <c>0x01</c> collection), it is not the EC feature channel, it belongs to a
/// controller this project already recognises, and its report descriptor declares feature report <c>0xA4</c>. Nothing
/// is written to a collection that misses any of those, and only the mode report is ever sent to one — the colour
/// frames stay with the documented ENE controller.
/// </para>
/// </remarks>
public static class HidOperatingModeCarriers
{
    /// <summary>The feature report id that carries the mode, as Acer's own controller sends it.</summary>
    public const int ReportId = 0xA4;

    /// <summary>
    /// The decision for one interface. <paramref name="declaresReport"/> is true when the interface's report
    /// descriptor contains feature report <see cref="ReportId"/>.
    /// </summary>
    public static HidOperatingModeCarrier Decide(
        int vendorId, int productId, int usagePage, int usage, bool declaresReport)
    {
        // The keyboard itself. The mode report is a vendor report, and a vendor report id written to a keyboard's own
        // input collection is a stuck key rather than a mode.
        if (usagePage == 0x01)
            return HidOperatingModeCarrier.Refused(
                $"standard HID interface (page 0x{usagePage:X2} usage 0x{usage:X2}) — input collections are never opened");

        if (usagePage < HidLightingControllers.FirstVendorUsagePage)
            return HidOperatingModeCarrier.Refused(
                $"standard HID page 0x{usagePage:X2} (usage 0x{usage:X2}) — the mode report belongs to a vendor page");

        // The Acer EC HID feature channel (page 0xFF05 usage 0x0001 on 0x1025, report 0xA0). It answers every EC
        // command and is the one collection where a wrong byte reaches the embedded controller itself — fan, power and
        // keyboard state live there. It is refused by name rather than by trusting its report descriptor, because a
        // descriptor that happened to declare 0xA4 would otherwise put vendor bytes into that channel.
        if (usagePage == 0xFF05 && usage == 0x0001)
            return HidOperatingModeCarrier.Refused(
                $"page 0x{usagePage:X4} usage 0x{usage:X2} is the Acer EC feature channel (report 0xA0)");

        // Only a vendor this project already recognises as an Acer keyboard controller. The rule stays mechanical — the
        // report descriptor decides which of them carries the mode — but it cannot reach a controller from somebody
        // else's keyboard that happens to declare report 0xA4.
        if (HidLightingControllers.Find(vendorId, productId) == null)
            return HidOperatingModeCarrier.Refused(
                $"0x{vendorId:X4}:0x{productId:X4} is not a recognised Acer keyboard controller");

        if (!declaresReport)
            return HidOperatingModeCarrier.Refused(
                $"no feature report 0x{ReportId:X2} in the report descriptor");

        return HidOperatingModeCarrier.ForWrite(
            $"0x{vendorId:X4}:0x{productId:X4} page 0x{usagePage:X4} usage 0x{usage:X2}");
    }
}

/// <summary>The outcome of <see cref="HidOperatingModeCarriers.Decide"/> for one interface.</summary>
/// <param name="Carrier">True when the interface may be sent the mode report.</param>
/// <param name="Description">The interface, for the log.</param>
/// <param name="Reason">Why it may not, or null.</param>
public sealed record HidOperatingModeCarrier(bool Carrier, string Description, string? Reason)
{
    public static HidOperatingModeCarrier ForWrite(string description) => new(true, description, null);

    public static HidOperatingModeCarrier Refused(string reason) => new(false, "", reason);
}
