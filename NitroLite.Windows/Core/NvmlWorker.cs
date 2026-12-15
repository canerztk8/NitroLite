using System.Runtime.InteropServices;
using System.Text.Json;

namespace NitroLite.Core;

internal sealed record NvmlReading(uint? PowerMw = null, ulong UsedBytes = 0, ulong TotalBytes = 0,
    uint Usage = 0, uint ClockMhz = 0, uint Temperature = 0, uint LimitMw = 0);

/// <summary>Only the child process loads NVML. A native access violation cannot be caught by the UI.</summary>
public static class NvmlWorker
{
    public const string Argument = "--nvml-worker";

    public static int Run()
    {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
        bool initialized = false;
        try
        {
            // Parent exit closes stdin. Only this loop owns the session and no handle survives between requests.
            while (Console.ReadLine() is { } request)
            {
                if (request is not ("sample" or "limit")) return 2;
                NvmlReading? result = null;
                initialized = initialized || NvmlInit() == 0;
                if (initialized && NvmlDeviceGetHandleByIndex(0, out var device) == 0 && device != IntPtr.Zero)
                    result = Read(device, request == "limit");

                if (result == null && initialized)
                {
                    initialized = false;
                    _ = NvmlShutdown();
                }
                Console.WriteLine(JsonSerializer.Serialize(result));
            }
            return 0;
        }
        catch (Exception ex) when (ex is IOException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return 1;
        }
        finally
        {
            if (initialized) _ = NvmlShutdown();
        }
    }

    private static NvmlReading? Read(IntPtr device, bool limitOnly)
    {
        if (limitOnly)
            return NvmlDeviceGetEnforcedPowerLimit(device, out uint limit) == 0
                ? new NvmlReading(LimitMw: limit) : null;

        int status = NvmlDeviceGetPowerUsage(device, out uint power);
        // Uninitialized, missing or lost device. Unsupported power alone does not rule out VRAM and temperature.
        if (status is 1 or 6 or 15) return null;
        if (NvmlDeviceGetMemoryInfo(device, out var memory) != 0) memory = default;
        if (NvmlDeviceGetUtilizationRates(device, out var usage) != 0 || usage.Gpu > 100) usage = default;
        if (NvmlDeviceGetClockInfo(device, 0, out uint clock) != 0) clock = 0;
        if (NvmlDeviceGetTemperature(device, 0, out uint temperature) != 0) temperature = 0;
        return new NvmlReading(status == 0 ? power : null, memory.Used, memory.Total, usage.Gpu, clock, temperature);
    }

    private const string NvmlDll = "nvml.dll";

    static NvmlWorker()
    {
        try
        {
            NativeLibrary.SetDllImportResolver(typeof(NvmlWorker).Assembly, (libraryName, assembly, searchPath) =>
            {
                if (libraryName.Equals("nvml.dll", StringComparison.OrdinalIgnoreCase) || libraryName.Equals("nvml", StringComparison.OrdinalIgnoreCase))
                {
                    // Enforce secure DLL resolution: strictly trusted system directories, never AppDir or CWD
                    string sys32Path = Path.Combine(Environment.SystemDirectory, "nvml.dll");
                    if (File.Exists(sys32Path))
                    {
                        return NativeLibrary.Load(sys32Path);
                    }

                    string nvsmiPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvml.dll");
                    if (File.Exists(nvsmiPath))
                    {
                        return NativeLibrary.Load(nvsmiPath);
                    }

                    return IntPtr.Zero;
                }
                return IntPtr.Zero;
            });
        }
        catch { }
    }

    [DllImport(NvmlDll, EntryPoint = "nvmlInit_v2")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NvmlInit();

    [DllImport(NvmlDll, EntryPoint = "nvmlShutdown")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NvmlShutdown();

    [DllImport(NvmlDll, EntryPoint = "nvmlDeviceGetHandleByIndex_v2")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NvmlDeviceGetHandleByIndex(uint index, out IntPtr device);

    [DllImport(NvmlDll, EntryPoint = "nvmlDeviceGetPowerUsage")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NvmlDeviceGetPowerUsage(IntPtr device, out uint powerMilliwatts);

    [DllImport(NvmlDll, EntryPoint = "nvmlDeviceGetEnforcedPowerLimit")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NvmlDeviceGetEnforcedPowerLimit(IntPtr device, out uint limitMilliwatts);
    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [DllImport(NvmlDll, EntryPoint = "nvmlDeviceGetUtilizationRates")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NvmlDeviceGetUtilizationRates(IntPtr device, out NvmlUtilization utilization);

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlMemory
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }

    [DllImport(NvmlDll, EntryPoint = "nvmlDeviceGetMemoryInfo")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NvmlDeviceGetMemoryInfo(IntPtr device, out NvmlMemory memory);

    [DllImport(NvmlDll, EntryPoint = "nvmlDeviceGetClockInfo")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NvmlDeviceGetClockInfo(IntPtr device, uint clockType, out uint clockMHz);

    [DllImport(NvmlDll, EntryPoint = "nvmlDeviceGetTemperature")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NvmlDeviceGetTemperature(IntPtr device, uint sensorType, out uint temp);
}
