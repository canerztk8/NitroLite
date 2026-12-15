using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

namespace NitroLite.Core;

/// <summary>One read-only helper for telemetry and power limits. A failed request never reuses its pipe.</summary>
internal sealed class NvmlClient : IDisposable
{
    private readonly object _gate = new();
    private readonly Func<Process?> _start;
    private readonly TimeSpan _timeout;
    private readonly TimeProvider _clock;
    private Process? _process;
    private int _failures;
    private long _failedAt;
    private bool _disposed;

    internal NvmlClient(Func<Process?>? start = null, TimeSpan? timeout = null, TimeProvider? clock = null)
    {
        _start = start ?? Start;
        _timeout = timeout ?? TimeSpan.FromSeconds(2);
        _clock = clock ?? TimeProvider.System;
    }

    private static Process? Start()
    {
        if (Assembly.GetEntryAssembly()?.GetName().Name != "NitroLite.Desktop" ||
            Environment.ProcessPath is not { } exe) return null;
        if (!File.Exists(Path.Combine(Environment.SystemDirectory, "nvml.dll")) &&
            !File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "NVIDIA Corporation", "NVSMI", "nvml.dll"))) return null;

        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true
        };
        // Only a framework-dependent launch through dotnet needs the DLL. In a single-file
        // release the renamed NitroLite.exe is the entire application, including this worker.
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "NitroLite.Desktop.dll"));
        info.ArgumentList.Add(NvmlWorker.Argument);
        return Process.Start(info);
    }

    internal NvmlReading? Read(bool limitOnly = false)
    {
        lock (_gate)
        {
            if (_disposed || (_failures > 0 && _clock.GetElapsedTime(_failedAt).TotalSeconds <
                Math.Min(60, 4 << (_failures - 1)))) return null;
            try
            {
                _process ??= _start();
                if (_process != null)
                {
                    _process.StandardInput.WriteLine(limitOnly ? "limit" : "sample");
                    var line = _process.StandardOutput.ReadLineAsync().WaitAsync(_timeout).GetAwaiter().GetResult()
                        ?? throw new EndOfStreamException("NVIDIA helper exited before replying.");
                    if (JsonSerializer.Deserialize<NvmlReading>(line) is { } result)
                    {
                        _failures = 0;
                        return result;
                    }
                }
            }
            catch (Exception ex)
            {
                Close(graceful: false);
                AppLog.Warn("NVIDIA helper unavailable, continuing with OS and firmware sensors", ex.Message);
            }

            _failedAt = _clock.GetTimestamp();
            _failures = Math.Min(5, _failures + 1);
            return null;
        }
    }

    private void Close(bool graceful)
    {
        using var process = _process;
        _process = null;
        if (process == null) return;
        try
        {
            if (graceful)
            {
                process.StandardInput.Close();
                if (process.WaitForExit(300)) return;
            }
            if (!process.HasExited) process.Kill();
        }
        catch (Exception ex) { AppLog.Warn("NVIDIA helper cleanup failed", ex.Message); }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            Close(graceful: true);
        }
    }
}
