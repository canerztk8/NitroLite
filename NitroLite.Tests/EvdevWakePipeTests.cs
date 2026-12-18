using System.Reflection;
using System.Runtime.InteropServices;
using NitroLite.Linux;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The Nitro key's wake pipe. The native calls cannot run on a Windows build machine, so this pins the two facts the
/// reader's correctness rests on: the pipe is created with <c>pipe2</c>, and with O_NONBLOCK so the drain that runs
/// before the first <c>poll</c> returns on an empty pipe instead of blocking the key listener forever.
/// </summary>
public class EvdevWakePipeTests
{
    private const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public |
                                     BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private static Type Device() =>
        typeof(RealEvdevSource).GetNestedType("RealEvdevDevice", BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("RealEvdevDevice was not found");

    [Fact]
    public void WakePipe_IsCreatedWithPipe2NonBlockingCloexec()
    {
        var device = Device();

        var import = device.GetMethods(Any)
            .Where(m => m.Name == "Pipe2")
            .Select(m => m.GetCustomAttribute<DllImportAttribute>())
            .SingleOrDefault();
        Assert.NotNull(import);
        Assert.Equal("pipe2", import!.EntryPoint);

        var flags = device.GetField("WakePipeFlags", Any);
        Assert.NotNull(flags);
        Assert.Equal(0x800 | 0x80000, (int)flags!.GetRawConstantValue()!); // O_NONBLOCK | O_CLOEXEC

        // The blocking pipe() import is gone, so nothing can create the pipe the old way.
        Assert.DoesNotContain(device.GetMethods(Any), m => m.GetCustomAttribute<DllImportAttribute>()?.EntryPoint == "pipe");
    }
}
