using System.Globalization;
using System.Text.Json.Nodes;

namespace NitroLite.Core.Hardware.Wmi;

/// <summary>One [in] parameter of a battery method, as the class declares it.</summary>
internal readonly record struct BatteryParameter(string Name, bool IsArray);

/// <summary>
/// The charge-limit interface (<c>WMID_GUID5</c>) without the <c>ManagementObject</c>: which method to call, what to
/// put in it and how to read the answer. The executor supplies the three delegates, so a test can supply fakes.
/// </summary>
/// <param name="methods">The method names on the class.</param>
/// <param name="parameters">The [in] parameters of a method, or null when it takes no input object.</param>
/// <param name="invoke">Calls a method with the given input (null for none); answers the [out] values in order.</param>
internal sealed class BatteryChargeControl(
    IReadOnlySet<string> methods,
    Func<string, IReadOnlyList<BatteryParameter>?> parameters,
    Func<string, IReadOnlyDictionary<string, object>?, IReadOnlyList<KeyValuePair<string, object?>>?> invoke)
{
    internal static readonly string[] GetMethods =
        { "GetBatteryHealthControlStatus", "GetBatteryHealthControl", "GetBatteryHealth", "GetBatteryCare", "GetBatteryChargeMode" };

    internal static readonly string[] SetMethods =
        { "SetBatteryHealthControl", "SetBatteryHealth", "SetBatteryCare", "SetBatteryChargeMode" };

    public BatteryReading Read()
    {
        try
        {
            var method = GetMethods.FirstOrDefault(methods.Contains);
            if (method == null) return default;

            var inputs = parameters(method);
            if (Has(inputs, "uBatteryNo") && Has(inputs, "uFunctionQuery"))
            {
                var input = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
                {
                    ["uBatteryNo"] = AcerWmiProtocol.BatteryHealthBatteryNo,
                    ["uFunctionQuery"] = AcerWmiProtocol.BatteryHealthFunctionHealthMode
                };
                if (Has(inputs, "uReserved"))
                    input["uReserved"] = new byte[AcerWmiProtocol.BatteryHealthGetReservedLength];

                var health = invoke(method, input);
                if (health == null) return default;

                var uReturn = TryGet(health, "uReturn", out var retVal) ? retVal : (uint)0;
                TryGet(health, "uFunctionStatus", out var status);

                // Bit 0 of uFunctionList is the health mode. acer-wmi-battery treats the state as invalid without it
                // and refuses to write; a firmware that lists no such field has said nothing either way.
                // The list in an answer that reports an error is not the firmware's word on anything.
                var answered = AcerWmiProtocol.IsBatteryHealthReturnOk(uReturn);
                var support = BatteryFunctionSupport.Unknown;
                if (TryGet(health, "uFunctionList", out var list) && answered && AcerWmiProtocol.TryConvertUnsigned(list, out var bits))
                {
                    support = (bits & AcerWmiProtocol.BatteryHealthFunctionHealthMode) != 0
                        ? BatteryFunctionSupport.Supported
                        : BatteryFunctionSupport.Unsupported;
                }

                var detail = answered && support != BatteryFunctionSupport.Unsupported
                    ? null
                    : $"{method}: uReturn={AcerWmiProtocol.FormatBatteryHealthReturn(uReturn)}, " +
                      $"uFunctionList={AcerWmiProtocol.FormatBatteryHealthReturn(list)}, " +
                      $"uFunctionStatus={AcerWmiProtocol.FormatBatteryHealthReturn(status)}";

                var mode = support == BatteryFunctionSupport.Unsupported
                    ? null
                    : AcerWmiProtocol.DecodeBatteryHealthControlStatus(uReturn, status);
                return new BatteryReading(mode, support, detail);
            }

            // The status getter only speaks its named parameters, and the legacy buffer only fits a single one.
            if (method == GetMethods[0] || inputs is { Count: > 1 }) return default;

            var outputs = invoke(method, LegacyInput(inputs, 0));
            return new BatteryReading(DecodeLegacy(outputs), BatteryFunctionSupport.Unknown, null);
        }
        catch
        {
            return default;
        }
    }

    /// <summary>Writes the limit. A call that throws is left to the caller, which knows about a wedged provider.</summary>
    public WmiOperationResult Write(BatteryChargeMode mode)
    {
        var method = SetMethods.FirstOrDefault(methods.Contains);
        if (method == null)
            return WmiOperationResult.NotSupported("WMID_GUID5 exposes no known charge-limit setter");

        var inputs = parameters(method);
        bool isHealthControl = Has(inputs, "uBatteryNo") && Has(inputs, "uFunctionMask") && Has(inputs, "uFunctionStatus");
        IReadOnlyDictionary<string, object>? input;
        if (!isHealthControl && inputs is not { Count: 1 })
            return WmiOperationResult.NotSupported($"{method} takes neither the named parameters nor a single value");

        if (isHealthControl)
        {
            var statusFlag = AcerWmiProtocol.EncodeBatteryHealthStatus(mode);
            if (!statusFlag.HasValue)
                return WmiOperationResult.NotSupported($"BatteryControl.SetBatteryHealthControl does not support {mode}");

            if (!Read().Offered)
                return WmiOperationResult.NotSupported("the firmware's uFunctionList does not include the health mode");

            var named = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
            {
                ["uBatteryNo"] = AcerWmiProtocol.BatteryHealthBatteryNo,
                ["uFunctionMask"] = AcerWmiProtocol.BatteryHealthFunctionHealthMode,
                ["uFunctionStatus"] = statusFlag.Value
            };
            if (Has(inputs, "uReservedIn"))
                named["uReservedIn"] = new byte[AcerWmiProtocol.BatteryHealthSetReservedLength];
            input = named;
        }
        else
        {
            input = LegacyInput(inputs, (byte)mode);
        }

        var outputs = invoke(method, input);
        var data = new JsonObject { ["method"] = method, ["batteryLimit"] = mode.ToString() };
        if (isHealthControl)
        {
            if (outputs == null)
                return WmiOperationResult.StatusError("BatteryControl.SetBatteryHealthControl returned no output");

            if (TryGet(outputs, "uReturn", out var retObj) && !AcerWmiProtocol.IsBatteryHealthReturnOk(retObj))
                return WmiOperationResult.StatusError(
                    $"BatteryControl.SetBatteryHealthControl returned uReturn={AcerWmiProtocol.FormatBatteryHealthReturn(retObj)}");
        }
        else
        {
            // No status check here: legacy WMID_GUID5 answers the mode it now holds, not a status code, so the low
            // byte of a scalar answer and byte 0 of a buffer answer are the mode itself.
            data["readBack"] = DecodeLegacy(outputs)?.ToString();
        }

        return WmiOperationResult.Success(data);
    }

    private static bool Has(IReadOnlyList<BatteryParameter>? inputs, string name) =>
        inputs != null && inputs.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    private static bool TryGet(IReadOnlyList<KeyValuePair<string, object?>> outputs, string name, out object? value)
    {
        foreach (var pair in outputs)
        {
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                value = pair.Value;
                return true;
            }
        }

        value = null;
        return false;
    }

    /// <summary>
    /// The input of the legacy shape: a four-byte buffer or a scalar, told apart by the parameter's type rather than by
    /// the method name, because the name has shipped under both shapes.
    /// </summary>
    private static Dictionary<string, object>? LegacyInput(IReadOnlyList<BatteryParameter>? inputs, byte mode)
    {
        if (inputs == null || inputs.Count == 0) return null;
        var first = inputs[0];
        return new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        {
            [first.Name] = first.IsArray ? AcerWmiProtocol.EncodeBatteryLimit(mode) : (ulong)mode
        };
    }

    /// <summary>
    /// The mode in a legacy answer: byte 0 of a buffer, or the low byte of a scalar. Neither carries a status code, so
    /// this deliberately does not decode one.
    /// </summary>
    private static BatteryChargeMode? DecodeLegacy(IReadOnlyList<KeyValuePair<string, object?>>? outputs)
    {
        if (outputs == null || outputs.Count == 0) return null;

        var value = outputs[0].Value;
        if (value is byte[] bytes) return AcerWmiProtocol.DecodeBatteryLimit(bytes);
        if (value == null) return null;

        try
        {
            var raw = Convert.ToUInt64(value, CultureInfo.InvariantCulture);
            var scalar = (BatteryChargeMode)(byte)(raw & 0xFF);
            return Enum.IsDefined(scalar) ? scalar : null;
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>What <c>uFunctionList</c> says about the health mode. Unknown when the firmware did not say.</summary>
internal enum BatteryFunctionSupport
{
    Unknown,
    Supported,
    Unsupported
}

/// <param name="Mode">The charge mode, or null when it could not be read.</param>
/// <param name="Support">Whether the firmware lists the health mode.</param>
/// <param name="Detail">The raw answer, when it is worth a log line.</param>
internal readonly record struct BatteryReading(BatteryChargeMode? Mode, BatteryFunctionSupport Support, string? Detail)
{
    /// <summary>False only on the firmware's own word that there is no health mode: an unread answer takes nothing away.</summary>
    public bool Offered => Support != BatteryFunctionSupport.Unsupported;

    /// <summary>The charge-limit fields of the worker's capability answer.</summary>
    public void AddCapability(JsonObject data, bool registered)
    {
        data["batteryLimit"] = registered && Offered;
        data["batteryLimitDetail"] = Detail;
    }

    /// <summary>The charge-limit fields of the worker's device-state answer.</summary>
    public void AddState(JsonObject data)
    {
        data["batteryLimitSupported"] = Offered;
        if (Mode.HasValue) data["batteryLimit"] = Mode.Value.ToString();
        if (Detail != null) data["batteryLimitDetail"] = Detail;
    }
}

/// <summary>
/// The direct-WMI charge-limit write with its whole outcome, for the hybrid controller only: it has to tell "the
/// firmware did not take it" from "taken, and nothing to read it back from", which a bool cannot say.
/// </summary>
internal interface IBatteryLimitWriter
{
    bool BatteryLimitKnownUnsupported { get; }

    Task<ReadBackResult> ApplyBatteryChargeModeAsync(BatteryChargeMode mode);
}
