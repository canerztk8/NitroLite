using System.Reflection;
using System.Runtime.InteropServices;
using NitroLite.Core.Hardware.Wmi;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// hid.dll's functions return the Win32 <c>BOOLEAN</c>, one byte. A <c>bool</c> return marshalled as the default
/// four-byte <c>BOOL</c> reads three bytes the callee never set, so a success can be read as a failure (or the reverse).
/// </summary>
public class HidDllImportTests
{
    [Fact]
    public void HidDllImports_ThatReturnBool_MarshalAsU1()
    {
        var assembly = typeof(WmiWorkerServer).Assembly;
        const BindingFlags all = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public |
                                 BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        var checkedImports = 0;
        var wrong = new List<string>();
        foreach (var type in assembly.GetTypes())
        {
            foreach (var method in type.GetMethods(all))
            {
                var import = method.GetCustomAttribute<DllImportAttribute>();
                if (import == null || !string.Equals(import.Value, "hid.dll", StringComparison.OrdinalIgnoreCase)) continue;
                if (method.ReturnType != typeof(bool)) continue;

                checkedImports++;
                var marshal = method.ReturnParameter.GetCustomAttribute<MarshalAsAttribute>();
                if (marshal?.Value != UnmanagedType.U1) wrong.Add($"{type.Name}.{method.Name}");
            }
        }

        Assert.True(checkedImports > 0, "no hid.dll import with a bool return was found; the check looks at nothing");
        Assert.True(wrong.Count == 0, "hid.dll returns BOOLEAN (1 byte); add [return: MarshalAs(UnmanagedType.U1)] to: " +
                                       string.Join(", ", wrong));
    }
}
