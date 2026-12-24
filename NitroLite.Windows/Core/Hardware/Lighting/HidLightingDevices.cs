using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using NitroLite.Core;
using NitroLite.Core.Hardware.Lighting;

namespace NitroLite.Windows.Core.Hardware.Lighting;

/// <summary>
/// Finds the vendor HID controller that carries this machine's keyboard colour, and opens it for exactly one kind of
/// write: the documented feature report.
/// </summary>
/// <remarks>
/// <para>
/// The walk is two-phase on purpose. Every HID interface is first opened with read access alone, only to learn its
/// vendor and product ids and its usage page; the write handle is opened afterwards, and only for an interface that
/// <see cref="HidLightingControllers.Decide"/> has already accepted. That ordering is what makes the safety rule
/// mechanical rather than a comment: a standard keyboard collection never gets a handle with write access, so no code
/// path in this build can put a lighting packet into one.
/// </para>
/// <para>
/// The result is cached for the process. A lighting write happens on every colour change and every Apply press, and a
/// SetupAPI walk per write would be the slowest part of a slider drag. <see cref="ResetCache"/> exists for the rescan
/// button and for tests.
/// </para>
/// </remarks>
public static class HidLightingDevices
{
    private static readonly object Gate = new();
    private static IHidLightingWriter? _cached;
    private static bool _probed;
    private static string _lastProbeDetail = "";
    private static DateTime _nullProbedAtUtc;

    /// <summary>The interface the cached lighting writer owns, so the mode list never opens it twice.</summary>
    private static string? _cachedInterfacePath;

    private static IReadOnlyList<IHidOperatingModeWriter>? _cachedModeWriters;
    private static bool _modeProbed;
    private static DateTime _nullModeProbedAtUtc;

    /// <summary>How long a "no controller" answer is trusted before the next request walks the HID stack again.</summary>
    internal static readonly TimeSpan NullProbeLifetime = TimeSpan.FromSeconds(30);

    /// <summary>Test seam: replaces the SetupAPI walk. Null in production.</summary>
    internal static Func<IHidLightingWriter?>? ProbeOverride { get; set; }

    /// <summary>Test seam: the clock for the "no controller" lifetime.</summary>
    internal static Func<DateTime> UtcNow { get; set; } = static () => DateTime.UtcNow;

    /// <summary>
    /// The controller found last, or null when none was found. A found controller is cached until a write through it
    /// fails; a "none found" answer is trusted for <see cref="NullProbeLifetime"/> only, so a keyboard that is plugged
    /// in or re-enumerated later is picked up without a restart.
    /// </summary>
    public static IHidLightingWriter? FindWriter()
    {
        lock (Gate)
        {
            if (_probed)
            {
                if (_cached != null) return _cached;
                if (UtcNow() - _nullProbedAtUtc < NullProbeLifetime) return null;
            }

            _probed = true;
            var found = ProbeOverride != null ? ProbeOverride() : Probe();
            _cached = found == null ? null : new InvalidatingWriter(found);
            if (_cached == null) _nullProbedAtUtc = UtcNow();
            return _cached;
        }
    }

    /// <summary>
    /// Drops the cached writer (disposing its handle) so the next <see cref="FindWriter"/> probes again. Called by the
    /// cached writer itself when a write fails, which is how a router's "forget the HID path" reaches this cache.
    /// </summary>
    internal static void Invalidate(IHidLightingWriter? only = null)
    {
        lock (Gate)
        {
            if (only != null && !ReferenceEquals(_cached, only)) return;
            _cached?.Dispose();
            _cached = null;
            _probed = false;
            _cachedInterfacePath = null;
            // The mode carriers are left alone on purpose: a colour write failing says nothing about them, and
            // disposing them here used to kill every carrier in the middle of a mode write that was already under way.
        }
    }

    /// <summary>
    /// Forgets the operating-mode carriers, disposing their handles, so the next <see cref="FindModeWriters"/> probes
    /// again. Called when a carrier write fails — a device that re-enumerated after sleep answers nothing until it is
    /// looked up again — and by a rescan.
    /// </summary>
    internal static void InvalidateModeWriters()
    {
        lock (Gate)
        {
            // Only marked stale, never disposed here: this is called from inside a carrier write, and the other
            // carriers are still queued in that caller's list. The next probe disposes the handles.
            _modeProbed = false;
            _nullModeProbedAtUtc = DateTime.MinValue;
        }
    }

    /// <summary>Wraps the probed writer so a failed or throwing write invalidates the cache.</summary>
    private sealed class InvalidatingWriter : IHidLightingWriter, IHidOperatingModeWriter
    {
        private readonly IHidLightingWriter _inner;
        private bool _disposed;

        public InvalidatingWriter(IHidLightingWriter inner) => _inner = inner;

        public string Description => _inner.Description;
        public string Protocol => _inner.Protocol;
        public bool CanWrite => _inner.CanWrite;
        public string? Refusal => _inner.Refusal;

        public bool TryWrite(KeyboardLightingFrame frame, out string? error)
        {
            // A frame the protocol cannot express (METEOR, TWINKLING on the ENE controller) is a refusal of the
            // effect, not a failed device. Treating it as a failure disposed a working handle and walked SetupAPI again
            // on every attempt; it is answered here, before the device is touched, and the cache is left alone.
            if (string.Equals(_inner.Protocol, "ene-kb5130", StringComparison.Ordinal) &&
                !EneKb5130Protocol.TryBuild(frame, out _, out var buildError))
            {
                error = buildError;
                return false;
            }

            bool ok;
            try
            {
                ok = _inner.TryWrite(frame, out error);
            }
            catch
            {
                Invalidate(this);
                throw;
            }

            if (!ok && _inner.CanWrite) Invalidate(this);
            return ok;
        }

        /// <summary>
        /// The operating-mode frame, when the wrapped controller has one. A frame that is refused before the device is
        /// touched (no frame for that mode, or a controller that only knows lighting) leaves the cache alone, exactly like
        /// an effect the protocol cannot express.
        /// </summary>
        public bool TryWriteOperatingMode(OperatingMode mode, out string? error)
        {
            if (_inner is not IHidOperatingModeWriter modeWriter ||
                !string.Equals(_inner.Protocol, "ene-kb5130", StringComparison.Ordinal))
            {
                error = "this controller has no operating-mode frame";
                return false;
            }

            if (!EneKb5130Protocol.TryBuildOperatingModeFrame(mode, out _))
            {
                error = $"the ENE KB5130 has no operating-mode frame for {mode}";
                return false;
            }

            bool ok;
            try
            {
                ok = modeWriter.TryWriteOperatingMode(mode, out error);
            }
            catch
            {
                Invalidate(this);
                throw;
            }

            if (!ok && _inner.CanWrite) Invalidate(this);
            return ok;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _inner.Dispose();
        }
    }

    /// <summary>What the last probe concluded, for the log when no controller was found.</summary>
    public static string LastProbeDetail
    {
        get
        {
            lock (Gate) return _lastProbeDetail;
        }
    }

    /// <summary>
    /// <see cref="ResetCache"/> for a caller on the window's thread, which must not wait for a search that is stuck on a
    /// slow device: when one is running, the reset follows on the pool as soon as that search is over.
    /// </summary>
    internal static void ResetCacheWithoutWaiting()
    {
        if (!Monitor.TryEnter(Gate))
        {
            _ = Task.Run(ResetCache);
            return;
        }

        try { ResetCache(); }
        finally { Monitor.Exit(Gate); }
    }

    /// <summary>Forgets the probe. Called by a rescan and by tests that need a fresh walk.</summary>
    public static void ResetCache()
    {
        lock (Gate)
        {
            _cached?.Dispose();
            _cached = null;
            _probed = false;
            _lastProbeDetail = "";
            _cachedInterfacePath = null;
            DisposeModeWriters();
        }
    }

    /// <summary>
    /// The vendor collections that declare the operating-mode feature report and are not the keyboard's colour
    /// controller, opened for one write only: <see cref="IHidOperatingModeWriter.TryWriteOperatingMode"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the list Acer's own lighting service keeps. On an AN16-61 the mode never moved with the one ENE write —
    /// the keyboard flashed in the right colour and the GPU limit stayed at 85 W — while Acer's controller, which sends
    /// the same report to every collection that declares it, did move it. So the mode is written here to each such
    /// collection, and the rule is the report descriptor rather than a model table: an interface that does not
    /// declare feature report <c>0xA4</c> is never opened.
    /// </para>
    /// <para>
    /// No colour frame ever goes to these handles. The list is empty when the machine has no such collection, which is
    /// every model whose mode is carried by the ENE controller alone.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<IHidOperatingModeWriter> FindModeWriters()
    {
        lock (Gate)
        {
            if (_modeProbed)
            {
                if (_cachedModeWriters is { Count: > 0 }) return _cachedModeWriters;
                if (UtcNow() - _nullModeProbedAtUtc < NullProbeLifetime)
                    return _cachedModeWriters ?? Array.Empty<IHidOperatingModeWriter>();

            }

            // Whatever was cached is dropped here, before the walk, never in the middle of a write that is still using
            // one of those writers.
            DisposeModeWriters();
            _modeProbed = true;

            // The lighting writer is found first: it owns one interface, and that interface is not opened a second
            // time here. It already carries the mode through its own writer.
            FindWriter();

            var writers = new List<IHidOperatingModeWriter>();
            var notes = new List<string>();
            try
            {
                foreach (var (path, info, description) in CarrierInterfaces(notes))
                {
                    var writer = OpenModeWriter(path, info, description);
                    if (writer != null) writers.Add(writer);
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("The operating-mode carriers could not be probed", $"{ex.GetType().Name}: {ex.Message}");
            }

            // One line per probe, so the log alone says whether this machine has a collection that declares the mode
            // report and, when it has none, what the recognised Acer collections answered instead.
            AppLog.Info(
                "Operating-mode carriers",
                writers.Count > 0
                    ? string.Join("; ", writers.ConvertAll(w => w.Description))
                    : notes.Count > 0
                        ? $"none declares feature report 0x{HidOperatingModeCarriers.ReportId:X2}: " +
                          string.Join("; ", notes.Distinct(StringComparer.OrdinalIgnoreCase))
                        : $"no collection declares feature report 0x{HidOperatingModeCarriers.ReportId:X2}");

            _cachedModeWriters = writers;
            if (writers.Count == 0) _nullModeProbedAtUtc = UtcNow();
            return writers;
        }
    }

    private static void DisposeModeWriters()
    {
        _modeProbed = false;
        if (_cachedModeWriters == null) return;
        foreach (var writer in _cachedModeWriters) (writer as IDisposable)?.Dispose();
        _cachedModeWriters = null;
    }

    /// <summary>
    /// Walks the HID interfaces and returns the first writable controller, or null. Never throws: a machine with a
    /// damaged HID stack answers "no controller", which is the same state as a machine without one.
    /// </summary>
    private static IHidLightingWriter? Probe()
    {
        try
        {
            return ProbeCore();
        }
        catch (Exception ex)
        {
            _lastProbeDetail = $"the HID probe failed ({ex.GetType().Name}: {ex.Message})";
            return null;
        }
    }

    private static IHidLightingWriter? ProbeCore()
    {
        _lastProbeDetail = "";
        var notes = new List<string>();
        foreach (var (path, identity) in Interfaces())
        {
            var decision = HidLightingControllers.Decide(
                identity.VendorId, identity.ProductId, identity.UsagePage, identity.Usage);

            if (!decision.Candidate) continue;

            if (!decision.Writable)
            {
                // Recognised but undocumented. It is recorded so the report can name the controller, and it is
                // never opened for writing.
                notes.Add($"{decision.Description}: {decision.Reason}");
                continue;
            }

            var writer = OpenWriter(path, decision, identity);
            if (writer != null)
            {
                _cachedInterfacePath = path;
                return writer;
            }

            notes.Add($"{decision.Description}: the write handle could not be opened");
        }

        // The walk itself may have failed and said why: that answer is more useful than "no controller".
        if (_lastProbeDetail.Length > 0) return null;

        _lastProbeDetail = notes.Count == 0
            ? "no Acer vendor HID lighting controller is attached"
            : string.Join("; ", notes.Distinct(StringComparer.OrdinalIgnoreCase));
        return null;
    }

    /// <summary>
    /// Every HID interface, with its identity and its feature-report capabilities, read through a read-only handle that
    /// is closed before the entry is handed out.
    /// </summary>
    private static IEnumerable<(string Path, HidInterfaceInfo Info)> Interfaces()
    {
        HidD_GetHidGuid(out var hidGuid);
        IntPtr deviceInfoSet = SetupDiGetClassDevs(ref hidGuid, null, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (deviceInfoSet == IntPtr.Zero || deviceInfoSet == new IntPtr(-1))
        {
            _lastProbeDetail = "SetupAPI refused the HID class enumeration";
            yield break;
        }

        try
        {
            var interfaceData = new SP_DEVICE_INTERFACE_DATA
            {
                cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>()
            };

            for (uint index = 0;
                 SetupDiEnumDeviceInterfaces(deviceInfoSet, IntPtr.Zero, ref hidGuid, index, ref interfaceData);
                 index++)
            {
                var path = InterfacePath(deviceInfoSet, ref interfaceData);
                if (path == null) continue;

                var identity = ReadIdentity(path);
                if (identity == null) continue;

                yield return (path, identity.Value);
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(deviceInfoSet);
        }
    }

    /// <summary>
    /// The vendor and product ids, the usage page, the feature report length and whether feature report 0xA4 is in the
    /// report descriptor, read through a read-only handle that is closed before this returns.
    /// </summary>
    private static HidInterfaceInfo? ReadIdentity(string path)
    {
        using SafeFileHandle handle = CreateFile(
            path, GenericRead, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid) return null;

        int vendorId = 0;
        int productId = 0;
        if (HidD_GetAttributes(handle, out var attributes))
        {
            vendorId = attributes.VendorID;
            productId = attributes.ProductID;
        }

        if (vendorId == 0 || productId == 0) return null;

        var info = new HidInterfaceInfo(vendorId, productId, 0, 0, 0, 0);
        if (!HidD_GetPreparsedData(handle, out IntPtr preparsed) || preparsed == IntPtr.Zero) return info;

        try
        {
            if (HidP_GetCaps(preparsed, out var caps) != HidpStatusSuccess) return info;

            info = new HidInterfaceInfo(
                vendorId, productId, caps.UsagePage, caps.Usage, caps.FeatureReportByteLength,
                ModeReportLength(preparsed, caps, HidOperatingModeCarriers.ReportId));
            return info;
        }
        finally
        {
            HidD_FreePreparsedData(preparsed);
        }
    }

    /// <summary>
    /// Returns the HidD_SetFeature buffer length only for a declared report that can hold the mode frame.
    /// </summary>
    private static int ModeReportLength(IntPtr preparsed, HIDP_CAPS caps, int reportId)
    {
        if (caps.NumberFeatureValueCaps == 0) return 0;

        var valueCaps = new HIDP_VALUE_CAPS[caps.NumberFeatureValueCaps];
        ushort length = caps.NumberFeatureValueCaps;
        if (HidP_GetValueCaps(HidPFeature, valueCaps, ref length, preparsed) != HidpStatusSuccess) return 0;

        if (length > valueCaps.Length) return 0;
        return ModeBufferLength(valueCaps.AsSpan(0, length), reportId, caps.FeatureReportByteLength);
    }

    internal static int ModeBufferLength(ReadOnlySpan<HIDP_VALUE_CAPS> values, int reportId, ushort bufferLength)
    {
        // BitField holds HID item flags. Require a value array large enough for the payload on its own,
        // then pad to the collection's FeatureReportByteLength as required by HidD_SetFeature.
        const int payloadBits = (EneKb5130Protocol.ReportLength - 1) * 8;
        foreach (var value in values)
        {
            if (value.ReportID != reportId) continue;
            long bits = (long)value.BitSize * value.ReportCount;
            if (bits >= payloadBits && bits <= (bufferLength - 1) * 8) return bufferLength;
        }
        return 0;
    }

    /// <summary>
    /// Opens the interface with write access — after the decision, never before — and binds the documented writer to
    /// it. The handle is owned by the writer from this point.
    /// </summary>
    private static IHidLightingWriter? OpenWriter(
        string path, HidLightingCandidate decision, HidInterfaceInfo identity)
    {
        SafeFileHandle handle = CreateFile(
            path, GenericRead | GenericWrite, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            return null;
        }

        if (identity.FeatureReportLength <= 0)
        {
            handle.Dispose();
            return null;
        }

        return new EneKb5130Writer(handle, decision.Description, identity.FeatureReportLength);
    }

    /// <summary>
    /// The interfaces that may be sent the operating-mode report: a vendor page whose report descriptor declares it,
    /// and not the interface the colour controller already owns.
    /// </summary>
    private static IEnumerable<(string Path, HidInterfaceInfo Info, string Description)> CarrierInterfaces(
        List<string> notes)
    {
        foreach (var (path, info) in Interfaces())
        {
            if (_cachedInterfacePath != null &&
                string.Equals(path, _cachedInterfacePath, StringComparison.OrdinalIgnoreCase))
                continue;

            var decision = HidOperatingModeCarriers.Decide(
                info.VendorId, info.ProductId, info.UsagePage, info.Usage, info.ModeReportLength > 0);
            if (!decision.Carrier)
            {
                // Only the interfaces that look like Acer keyboard collections: the rest of a HID namespace is not the
                // reader's business and fills the log with noise.
                if (HidLightingControllers.Find(info.VendorId, info.ProductId) != null)
                    notes.Add(
                        $"0x{info.VendorId:X4}:0x{info.ProductId:X4} page 0x{info.UsagePage:X4} " +
                        $"usage 0x{info.Usage:X2}: {decision.Reason}");
                continue;
            }

            yield return (path, info, decision.Description);
        }
    }

    private static IHidOperatingModeWriter? OpenModeWriter(
        string path, HidInterfaceInfo info, string description)
    {
        SafeFileHandle handle = CreateFile(
            path, GenericRead | GenericWrite, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            return null;
        }

        if (info.ModeReportLength < EneKb5130Protocol.ReportLength)
        {
            handle.Dispose();
            return null;
        }

        return new AcerOperatingModeWriter(handle, description, info.ModeReportLength, InvalidateModeWriters);
    }

    /// <summary>
    /// Opens the embedded controller's feature channel for <see cref="AcerEcModeChannel"/>, or returns null with the
    /// reason. Not cached: a mode change is rare, and a handle from before a sleep would answer nothing. The keyboard's
    /// colour controller and the 0xA4 carriers never come through here, and this interface never comes through them.
    /// </summary>
    internal static SafeFileHandle? OpenEcModeChannel(out string? error)
    {
        lock (Gate)
        {
            foreach (var (path, info) in Interfaces())
            {
                if (!AcerEcModeProtocol.IsChannel(
                        info.VendorId, info.ProductId, info.UsagePage, info.Usage, info.FeatureReportLength))
                    continue;

                SafeFileHandle handle = CreateFile(
                    path, GenericRead | GenericWrite, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
                if (!handle.IsInvalid)
                {
                    error = null;
                    return handle;
                }

                error = $"the controller's channel could not be opened (win32 {Marshal.GetLastWin32Error()})";
                handle.Dispose();
                return null;
            }

            error = "this machine has no Acer controller channel";
            return null;
        }
    }

    /// <summary>One HID interface as the walk found it. Immutable: nothing about it is guessed or filled in later.</summary>
    private readonly record struct HidInterfaceInfo(
        int VendorId, int ProductId, int UsagePage, int Usage, int FeatureReportLength, int ModeReportLength);

    private static string? InterfacePath(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA interfaceData)
    {
        uint required = 0;
        SetupDiGetDeviceInterfaceDetail(
            deviceInfoSet, ref interfaceData, IntPtr.Zero, 0, ref required, IntPtr.Zero);
        if (required == 0) return null;

        IntPtr detail = Marshal.AllocHGlobal((int)required);
        try
        {
            Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
            if (!SetupDiGetDeviceInterfaceDetail(
                    deviceInfoSet, ref interfaceData, detail, required, ref required, IntPtr.Zero))
                return null;

            return Marshal.PtrToStringAuto(new IntPtr(detail.ToInt64() + 4));
        }
        finally
        {
            Marshal.FreeHGlobal(detail);
        }
    }

    #region Win32 P/Invoke

    private const uint DigcfPresent = 0x02;
    private const uint DigcfDeviceInterface = 0x10;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareReadWrite = 0x00000003;
    private const uint OpenExisting = 3;
    private const int HidpStatusSuccess = 0x00110000;
    private const int HidPFeature = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDD_ATTRIBUTES
    {
        public uint Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;

        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [DllImport("hid.dll")]
    private static extern void HidD_GetHidGuid(out Guid hidGuid);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetAttributes(SafeFileHandle hidDeviceObject, out HIDD_ATTRIBUTES attributes);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);

    [DllImport("hid.dll")]
    private static extern int HidP_GetValueCaps(
        int reportType, [In, Out] HIDP_VALUE_CAPS[] valueCaps, ref ushort valueCapsLength, IntPtr preparsedData);

    /// <summary>
    /// Keep all 72 bytes of hidpi.h's HIDP_VALUE_CAPS, including the final 16-byte union.
    /// HidP_GetValueCaps takes a record count and writes the full native stride for each record.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct HIDP_VALUE_CAPS
    {
        public ushort UsagePage;
        public byte ReportID;
        public byte IsAlias;
        public ushort BitField;
        public ushort LinkCollection;
        public ushort LinkUsage;
        public ushort LinkUsagePage;
        public byte IsRange;
        public byte IsStringRange;
        public byte IsDesignatorRange;
        public byte IsAbsolute;
        public byte HasNull;
        public byte Reserved;
        public ushort BitSize;
        public ushort ReportCount;
        public ushort Reserved2a;
        public ushort Reserved2b;
        public ushort Reserved2c;
        public ushort Reserved2d;
        public ushort Reserved2e;
        public uint UnitsExp;
        public uint Units;
        public int LogicalMin;
        public int LogicalMax;
        public int PhysicalMin;
        public int PhysicalMax;
        public ushort UsageMin;
        public ushort UsageMax;
        public ushort StringMin;
        public ushort StringMax;
        public ushort DesignatorMin;
        public ushort DesignatorMax;
        public ushort DataIndexMin;
        public ushort DataIndexMax;
    }

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, string? enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(
        IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData,
        uint deviceInterfaceDetailDataSize, ref uint requiredSize, IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes,
        uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    #endregion
}
