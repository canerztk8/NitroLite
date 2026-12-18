using System.Runtime.InteropServices;
using NitroLite.Core;

namespace NitroLite.Linux;

/// <summary>One <c>struct input_event</c>, reduced to the three fields the listener reads.</summary>
/// <remarks>
/// The kernel's struct is <c>timeval</c> + <c>type</c> + <c>code</c> + <c>value</c>, and the timeval is two machine
/// words: 16 bytes on a 64-bit build and 8 on a 32-bit one. That is the whole reason the size is computed rather than
/// hard-coded — a fixed 24 would read every event on a 32-bit install at the wrong offset and report nonsense.
/// </remarks>
public readonly record struct EvdevEvent(ushort Type, ushort Code, int Value)
{
    /// <summary><c>EV_KEY</c>: a key or button changed state.</summary>
    public const ushort TypeKey = 0x01;

    /// <summary><c>KEY_PROG1</c>. What <c>acer-wmi</c> reports for the Nitro key on most models.</summary>
    public const int KeyProg1 = 148;

    /// <summary><c>KEY_PROG3</c>. The other code the same driver uses.</summary>
    public const int KeyProg3 = 202;

    /// <summary>The value a press carries; 0 is the release and 2 is an autorepeat.</summary>
    public const int ValuePress = 1;

    /// <summary>True when this event is the Nitro key going down.</summary>
    public bool IsNitroKeyPress =>
        Type == TypeKey && Value == ValuePress && (Code == KeyProg1 || Code == KeyProg3);

    /// <summary>Reads one event out of <paramref name="buffer"/>, or returns false when it is too short.</summary>
    public static bool TryParse(ReadOnlySpan<byte> buffer, int eventSize, out EvdevEvent value)
    {
        value = default;
        if (eventSize < 8 || buffer.Length < eventSize) return false;

        // The payload sits at the end of the struct on both word sizes, so the offset is derived rather than assumed.
        int offset = eventSize - 8;
        value = new EvdevEvent(
            BitConverter.ToUInt16(buffer[offset..]),
            BitConverter.ToUInt16(buffer[(offset + 2)..]),
            BitConverter.ToInt32(buffer[(offset + 4)..]));
        return true;
    }
}

/// <summary>One open <c>/dev/input/event*</c> device.</summary>
/// <remarks>
/// An interface rather than a <see cref="FileStream"/> so the listener can be driven from a test: a real evdev device
/// needs a kernel, a driver and a user in the <c>input</c> group, and a test that needed all three would never run.
/// </remarks>
public interface IEvdevDevice : IDisposable
{
    /// <summary>The name the driver reports through <c>EVIOCGNAME</c>, e.g. <c>Acer WMI hotkeys</c>.</summary>
    string Name { get; }

    /// <summary><c>sizeof(struct input_event)</c> for this process.</summary>
    int EventSize { get; }

    /// <summary>True when the device advertises <paramref name="code"/> in its <c>EV_KEY</c> bitmap.</summary>
    bool SupportsKey(int code);

    /// <summary>Reads raw bytes, blocking until at least one event is available. Zero means the device closed.</summary>
    int Read(Span<byte> buffer);

    /// <summary>
    /// Reads raw bytes, waiting at most <paramref name="timeout"/>: zero means the device closed, a negative number
    /// means nothing arrived in time. A reader that loops on this can notice a stop request between waits instead of
    /// depending on the close to wake a blocked read. The default is the blocking read, for devices that cannot time
    /// out.
    /// </summary>
    int Read(Span<byte> buffer, TimeSpan timeout) => Read(buffer);

    /// <summary>
    /// Wakes a reader parked in <see cref="Read(Span{byte})"/>, so it can look at its stop flag.
    /// </summary>
    /// <remarks>
    /// A blocking <c>read()</c> on an evdev node does not return when another thread closes the descriptor, so a
    /// listener that wants to stop has to unblock it from outside. The real device holds a pipe beside the event
    /// descriptor and polls both, which is what makes "wait for the key, wake up for nothing else" possible. A device
    /// that only knows the timed read has nothing to wake and leaves this empty.
    /// </remarks>
    void Wake() { }
}

/// <summary>Finds and opens the input devices on this machine.</summary>
public interface IEvdevSource
{
    /// <summary>
    /// Every device this process may read. A device that refuses the open is skipped rather than reported: on a stock
    /// install that is all of them, and it is not an error.
    /// </summary>
    IReadOnlyList<IEvdevDevice> OpenAll();
}

/// <summary>
/// The real <c>/dev/input</c> tree, read through libc.
/// </summary>
/// <remarks>
/// <para>
/// <c>ioctl</c> is the only way to ask a device its name and its capabilities: <c>EVIOCGNAME</c> and
/// <c>EVIOCGBIT</c> are not files, so there is nothing to read. The file descriptor comes from the
/// <see cref="FileStream"/> the device is opened with, which keeps the read path on the ordinary .NET API.
/// </para>
/// <para>
/// Nothing here throws out of <see cref="OpenAll"/>: a missing <c>/dev/input</c>, a device that vanishes between the
/// listing and the open, and a permission refusal all end the same way, with a shorter list.
/// </para>
/// </remarks>
public sealed class RealEvdevSource : IEvdevSource
{
    /// <summary>Where the kernel puts one character device per input device.</summary>
    public const string DeviceRoot = "/dev/input";

    /// <summary>The name prefix of the character devices, as opposed to the legacy <c>event</c>-less nodes.</summary>
    public const string DevicePrefix = "event";

    /// <summary><c>_IOC_READ</c>: the direction bits say the kernel writes the answer back to the caller.</summary>
    internal const uint IocRead = 2;

    /// <summary>The <c>type</c> byte every evdev ioctl carries: <c>'E'</c>.</summary>
    internal const byte EvdevMagic = (byte)'E';

    /// <summary>
    /// The <c>_IOC</c> encoding the kernel expects: direction at bit 30, size at 16, type at 8, number at 0.
    /// </summary>
    /// <remarks>
    /// The type and the number used to be the other way round, so every request named a different ioctl —
    /// <c>EVIOCGNAME(256)</c> came out as <c>0x81000645</c> instead of <c>0x81004506</c> — and the kernel answered
    /// <c>ENOTTY</c>. The device name was always empty and no key was ever advertised, which is why the Nitro key
    /// never worked on Linux. It lives here rather than inside the device so the encoding can be asserted against
    /// the kernel's own numbers without a device to open.
    /// </remarks>
    internal static nuint IoctlRequest(uint number, int size) =>
        (nuint)((IocRead << 30) | (((uint)size & 0x3FFF) << 16) | ((uint)EvdevMagic << 8) | (number & 0xFF));

    public IReadOnlyList<IEvdevDevice> OpenAll()
    {
        var devices = new List<IEvdevDevice>();

        string[] paths;
        try
        {
            if (!Directory.Exists(DeviceRoot)) return devices;
            paths = Directory.GetFiles(DeviceRoot, DevicePrefix + "*");
        }
        catch (Exception ex)
        {
            AppLog.Warn("The input devices could not be listed", ex.Message);
            return devices;
        }

        Array.Sort(paths, StringComparer.Ordinal);

        foreach (var path in paths)
        {
            try
            {
                devices.Add(RealEvdevDevice.Open(path));
            }
            catch (UnauthorizedAccessException)
            {
                // The normal answer for a user who is not in the input group. The listener reports the hint once.
            }
            catch (Exception ex)
            {
                AppLog.Info("The input device could not be opened", $"{path}: {ex.Message}");
            }
        }

        return devices;
    }

    private sealed class RealEvdevDevice : IEvdevDevice
    {
        private const uint EvIocGName = 0x06;
        private const uint EvIocGBit = 0x20;
        private const ushort EvKey = 0x01;
        private const int KeyMax = 0x2FF;

        private const short PollIn = 0x001;
        private const short PollErr = 0x008;
        private const short PollHup = 0x010;
        private const short PollNval = 0x020;

        private readonly FileStream _stream;
        private readonly int _fd;
        private readonly object _readGate = new();
        private volatile bool _closing;

        /// <summary>Read end of the wake pipe, or -1 until the first blocking read has created it.</summary>
        private int _wakeRead = -1;

        /// <summary>Write end of the wake pipe: one byte written here ends the wait inside the blocking read.</summary>
        private int _wakeWrite = -1;

        private RealEvdevDevice(FileStream stream, string name)
        {
            _stream = stream;
            _fd = (int)stream.SafeFileHandle.DangerousGetHandle();
            Name = name;
        }

        public string Name { get; }

        public int EventSize => IntPtr.Size == 8 ? 24 : 16;

        public static RealEvdevDevice Open(string path)
        {
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 0, FileOptions.None);
            try
            {
                return new RealEvdevDevice(stream, ReadName(stream));
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        private static string ReadName(FileStream stream)
        {
            int fd = (int)stream.SafeFileHandle.DangerousGetHandle();
            const int length = 256;

            IntPtr buffer = Marshal.AllocHGlobal(length);
            try
            {
                if (Ioctl(fd, Request(EvIocGName, length), buffer) < 0) return "";

                var bytes = new byte[length];
                Marshal.Copy(buffer, bytes, 0, length);

                int end = Array.IndexOf(bytes, (byte)0);
                if (end < 0) end = bytes.Length;
                return System.Text.Encoding.UTF8.GetString(bytes, 0, end).Trim();
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        public bool SupportsKey(int code)
        {
            if (code < 0 || code > KeyMax) return false;

            // EV_KEY has to be advertised first: a device with no key events has no key bitmap to ask about.
            if (!HasEventType(EvKey)) return false;

            int length = (KeyMax + 1 + 7) / 8;
            var bits = new byte[length];

            IntPtr buffer = Marshal.AllocHGlobal(length);
            try
            {
                if (Ioctl(_fd, Request(EvIocGBit + EvKey, length), buffer) < 0) return false;
                Marshal.Copy(buffer, bits, 0, length);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }

            return (bits[code / 8] & (1 << (code % 8))) != 0;
        }

        private bool HasEventType(ushort type)
        {
            const int length = 8;
            var bits = new byte[length];

            IntPtr buffer = Marshal.AllocHGlobal(length);
            try
            {
                if (Ioctl(_fd, Request(EvIocGBit, length), buffer) < 0) return false;
                Marshal.Copy(buffer, bits, 0, length);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }

            return (bits[type / 8] & (1 << (type % 8))) != 0;
        }

        /// <summary><c>_IOC(_IOC_READ, 'E', nr, size)</c>, which is how every evdev ioctl number is built.</summary>
        private static nuint Request(uint nr, int size) => IoctlRequest(nr, size);

        /// <summary>
        /// Waits for an event with no timeout at all, and reads only when one is there.
        /// </summary>
        /// <remarks>
        /// <c>poll()</c> waits on the device and on the wake pipe at once, so an idle device costs no wake-ups: the four
        /// per second the old 250 ms slice caused were pure idle cost, and the slice existed only because a close
        /// cannot unblock a parked <c>read()</c>. <see cref="Wake"/> writes the pipe, which is the signal that replaces
        /// the slice, and the closing flag is checked after every wake so a stop is never missed.
        /// </remarks>
        public int Read(Span<byte> buffer)
        {
            lock (_readGate)
            {
                if (_closing) return 0;

                // A pipe that cannot be created leaves nothing to wake the reader with, and the timed read is then the
                // only correct wait: a stop would otherwise wait for the next key press.
                if (!EnsureWakePipe()) return ReadSliceCore(buffer, TimeSpan.FromMilliseconds(250));

                var fds = new PollFd[2];
                fds[0] = new PollFd { Fd = _fd, Events = PollIn };

                // The wake pipe is level-triggered: a byte left over from an earlier wake would make every later wait
                // return at once, so it is drained before the wait rather than after it.
                DrainWakePipe();

                // Dispose sets the flag before it wakes: a wake that landed before the drain was just swallowed by it,
                // so the flag is the only trace of it left.
                if (_closing) return 0;
                fds[1] = new PollFd { Fd = _wakeRead, Events = PollIn };

                var ready = Poll(ref fds[0], 2, -1);
                if (ready < 0) return -1; // EINTR and friends: the caller looks at its stop flag and waits again
                if (_closing) return 0;

                if ((fds[0].Revents & (PollErr | PollHup | PollNval)) != 0 && (fds[0].Revents & PollIn) == 0) return 0;
                if ((fds[0].Revents & PollIn) == 0) return -1; // woken by the pipe, or a spurious wake-up

                return _stream.Read(buffer);
            }
        }

        /// <summary>Wakes a reader parked in the blocking read. Harmless when no reader is waiting.</summary>
        public void Wake()
        {
            int fd = _wakeWrite;
            if (fd < 0) return;

            try
            {
                // One byte is the signal; the read end is drained before the next wait.
                WriteToFd(fd);
            }
            catch (Exception ex)
            {
                // A closed pipe just means the device is already being torn down.
                AppLog.Info("The input device could not be woken", ex.Message);
            }
        }

        private void DrainWakePipe()
        {
            if (_wakeRead < 0) return;

            // A plain array rather than a span: a Span parameter in a P/Invoke is not something this build can prove on
            // Linux (the code cannot be exercised on the machine it was written on), and a managed array is unambiguous.
            var scratch = new byte[16];
            try
            {
                // The pipe is non-blocking: read() returns -1/EAGAIN once it is empty, which ends the loop.
                while (ReadFromFd(_wakeRead, scratch, (nuint)scratch.Length) > 0) { }
            }
            catch (Exception)
            {
                // Nothing left to drain, or the pipe is closing: either way the wait below is still correct.
            }
        }

        private bool EnsureWakePipe()
        {
            if (_wakeRead >= 0 && _wakeWrite >= 0) return true;

            var fds = new int[2];
            try
            {
                if (Pipe2(fds, WakePipeFlags) != 0) return false;
            }
            catch (Exception ex)
            {
                AppLog.Info("The input device has no wake pipe", ex.Message);
                return false;
            }

            _wakeRead = fds[0];
            _wakeWrite = fds[1];
            return true;
        }

        /// <summary>The timed wait, kept for a machine where the wake pipe cannot be created.</summary>
        private int ReadSliceCore(Span<byte> buffer, TimeSpan timeout)
        {
            if (_closing) return 0;

            var fds = new PollFd { Fd = _fd, Events = PollIn };
            var ms = (int)Math.Clamp(timeout.TotalMilliseconds, 0, 5000);
            var ready = Poll(ref fds, 1, ms);
            if (ready < 0) return -1; // EINTR and friends: try again on the next slice
            if (ready == 0) return -1;
            if ((fds.Revents & (PollErr | PollHup | PollNval)) != 0 && (fds.Revents & PollIn) == 0) return 0;

            return _stream.Read(buffer);
        }

        /// <summary>
        /// Waits in <c>poll()</c> for an event and reads only when one is there, so the call never sits in a blocking
        /// <c>read()</c> that holds the descriptor: closing a descriptor another thread is blocked on does not wake it.
        /// </summary>
        public int Read(Span<byte> buffer, TimeSpan timeout)
        {
            lock (_readGate) return ReadSliceCore(buffer, timeout);
        }

        public void Dispose()
        {
            _closing = true;

            // Waking first means a reader parked in the blocking wait notices the close immediately, and the pipe can
            // then be released without leaving a writer behind.
            Wake();

            // A reader inside Read(…, timeout) leaves within one poll slice. Waiting for it here means the descriptor
            // is never closed under a thread that still uses it (and the number cannot be reused by another open).
            var taken = false;
            try
            {
                taken = Monitor.TryEnter(_readGate, TimeSpan.FromSeconds(1));
                _stream.Dispose();

                int wakeRead = _wakeRead;
                int wakeWrite = _wakeWrite;
                _wakeRead = -1;
                _wakeWrite = -1;
                if (wakeRead >= 0) _ = CloseFd(wakeRead);
                if (wakeWrite >= 0) _ = CloseFd(wakeWrite);
            }
            finally
            {
                if (taken) Monitor.Exit(_readGate);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PollFd
        {
            public int Fd;
            public short Events;
            public short Revents;
        }

        [DllImport("libc", EntryPoint = "poll", SetLastError = true)]
        private static extern int Poll(ref PollFd fds, nuint count, int timeoutMs);

        [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
        private static extern int Ioctl(int fd, nuint request, IntPtr argument);

        /// <summary><c>O_NONBLOCK | O_CLOEXEC</c> (0x800 | 0x80000, the same on x86_64 and aarch64).</summary>
        /// <remarks>
        /// Non-blocking is what makes <see cref="DrainWakePipe"/> safe: it reads before the first poll, and a blocking
        /// read of an empty pipe would never return.
        /// </remarks>
        internal const int WakePipeFlags = 0x800 | 0x80000;

        [DllImport("libc", EntryPoint = "pipe2", SetLastError = true)]
        private static extern int Pipe2(int[] fds, int flags);

        /// <summary>Writes the one byte that ends a wait on the wake pipe.</summary>
        private static void WriteToFd(int fd) => _ = WriteFd(fd, [1], 1);

        [DllImport("libc", EntryPoint = "write", SetLastError = true)]
        private static extern nint WriteFd(int fd, byte[] buffer, nuint count);

        [DllImport("libc", EntryPoint = "read", SetLastError = true)]
        private static extern nint ReadFromFd(int fd, byte[] buffer, nuint count);

        [DllImport("libc", EntryPoint = "close", SetLastError = true)]
        private static extern int CloseFd(int fd);
    }
}
