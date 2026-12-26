using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;

namespace NitroLite.Core;

/// <summary>
/// Late-bound calls on a COM automation object, without the C# <c>dynamic</c> keyword.
/// </summary>
/// <remarks>
/// The release package is trimmed, and there the <c>dynamic</c> COM binder ends the process with an access violation
/// (in <c>ITypeInfo.ReleaseTypeAttr</c>) that no catch block sees. A build that is not trimmed, which is what the tests
/// run on, does not show it. These calls go through the runtime's own IDispatch support, which works in both.
/// </remarks>
[UnconditionalSuppressMessage("Trimming", "IL2075",
    Justification = "The members belong to a COM object and are resolved through IDispatch; there is nothing to trim.")]
internal static class ComLateBinding
{
    public static object? Call(object target, string method, params object?[] arguments) =>
        target.GetType().InvokeMember(method, BindingFlags.InvokeMethod, null, target, arguments,
            CultureInfo.InvariantCulture);

    public static object Get(object target, string property) =>
        target.GetType().InvokeMember(property, BindingFlags.GetProperty, null, target, null,
            CultureInfo.InvariantCulture)
        ?? throw new InvalidOperationException($"The COM property {property} has no value.");

    public static void Set(object target, string property, object? value) =>
        target.GetType().InvokeMember(property, BindingFlags.SetProperty, null, target, [value],
            CultureInfo.InvariantCulture);
}
