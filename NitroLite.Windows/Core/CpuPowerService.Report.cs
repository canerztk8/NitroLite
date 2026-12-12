using System.Text;

namespace NitroLite.Core;

public partial class CpuPowerService
{
    // Standard setting aliases and identifiers from powercfg /qh. No shell is started during collection.
    private static readonly Guid DiskGroup = new("0012ee47-9041-4b5d-9b77-535fba8b1442");
    private static readonly Guid SleepGroup = new("238c9fa8-0aad-41ed-83f4-97be242c8f20");
    private static readonly Guid PcieGroup = new("501a4d13-42af-4429-9fd1-a8218c268e20");
    private static readonly Guid CpuGroup = new("54533251-82be-4824-96c1-47b60b740d00");
    private static readonly Guid DisplayGroup = new("7516b95f-f776-4464-8c53-06167f40cc99");
    private static readonly Guid BatteryGroup = new("e73a048d-bf27-4f12-9731-8b2076e8891f");
    private static readonly (Guid Group, Guid Setting, string Alias)[] ReportSettings =
    [
        (DiskGroup, new("51dea550-bb38-4bc4-991b-eacf37be5ec8"), "DISKMAXPOWER"),
        (DiskGroup, new("6738e2c4-e8a5-4a42-b16a-e040e769756e"), "DISKIDLE"),
        (DiskGroup, new("80e3c60e-bb94-4ad8-bbe0-0d3195efc663"), "DISKBURSTIGNORE"),
        (DiskGroup, new("d639518a-e56d-4345-8af2-b9f32fb26109"), "NVMEPRIMARYIDLETIMEOUT"),
        (DiskGroup, new("fc7372b6-ab2d-43ee-8797-15e9841f2cca"), "DISKNVMENOPPME"),
        (SleepGroup, new("1a34bdc3-7e6b-442e-a9d0-64b6ef378e84"), "LEGACYRTCMITIGATION"),
        (SleepGroup, new("25dfa149-5dd1-4736-b5ab-e8a37b5b8187"), "AWAYMODE"),
        (SleepGroup, new("29f6c1db-86da-48c5-9fdb-f2b67b1f44da"), "STANDBYIDLE"),
        (SleepGroup, new("7bc4a2f9-d8fc-4469-b07b-33eb785aaca0"), "UNATTENDSLEEP"),
        (SleepGroup, new("94ac6d29-73ce-41a6-809f-6363ba21b47e"), "HYBRIDSLEEP"),
        (SleepGroup, new("9d7815a6-7ee4-497e-8888-515a05f02364"), "HIBERNATEIDLE"),
        (SleepGroup, new("a4b195f5-8225-47d8-8012-9d41369786e2"), "SYSTEMREQUIRED"),
        (SleepGroup, new("abfc2519-3608-4c2a-94ea-171b0ed546ab"), "ALLOWSTANDBY"),
        (SleepGroup, new("bd3b718a-0680-4d9d-8ab2-e1d2b4ac806d"), "RTCWAKE"),
        (SleepGroup, new("d4c1d4c8-d5cc-43d3-b83e-fc51215cb04d"), "REMOTEFILESLEEP"),
        (PcieGroup, new("ee12f906-d277-404b-b6da-e5fa1a576df5"), "ASPM"),
        (CpuGroup, new("06cadf0e-64ed-448a-8927-ce7bf90eb35d"), "PERFINCTHRESHOLD"),
        (CpuGroup, new("06cadf0e-64ed-448a-8927-ce7bf90eb35e"), "PERFINCTHRESHOLD1"),
        (CpuGroup, new("0cc5b647-c1df-4637-891a-dec35c318583"), "CPMINCORES"),
        (CpuGroup, new("0cc5b647-c1df-4637-891a-dec35c318584"), "CPMINCORES1"),
        (CpuGroup, new("12a0ab44-fe28-4fa9-b3bd-4b64f44960a6"), "PERFDECTHRESHOLD"),
        (CpuGroup, new("12a0ab44-fe28-4fa9-b3bd-4b64f44960a7"), "PERFDECTHRESHOLD1"),
        (CpuGroup, new("12fd031f-53d2-4bf4-ac6d-c699fc9538c7"), "HETEROCONTAINMENTHYBRIDIMPUTILTHRESHOLD"),
        (CpuGroup, new("1a98ad09-af22-42ca-8e61-f0a5802c270a"), "RESTRICTIONCOUNT"),
        (CpuGroup, new("1facfc65-a930-4bc5-9f38-504ec097bbc0"), "HETEROCLASS1INITIALPERF"),
        (CpuGroup, new("2430ab6f-a520-44a2-9601-f7f23b5134b1"), "CPCONCURRENCY"),
        (CpuGroup, new("2ddd5a84-5a71-437e-912a-db0b8c788732"), "CPINCREASETIME"),
        (CpuGroup, new("36687f9e-e3a5-4dbf-b1dc-15eb381c6863"), "PERFEPP"),
        (CpuGroup, new("36687f9e-e3a5-4dbf-b1dc-15eb381c6864"), "PERFEPP1"),
        (CpuGroup, new("36687f9e-e3a5-4dbf-b1dc-15eb381c6865"), "PERFEPP2"),
        (CpuGroup, new("3b04d4fd-1cc7-4f23-ab1c-d1337819c4bb"), "THROTTLING"),
        (CpuGroup, new("4009efa7-e72d-4cba-9edf-91084ea8cbc3"), "HETEROINCREASETIME"),
        (CpuGroup, new("40fbefc7-2e9d-4d25-a185-0cfd8574bac6"), "PERFDECPOL"),
        (CpuGroup, new("40fbefc7-2e9d-4d25-a185-0cfd8574bac7"), "PERFDECPOL1"),
        (CpuGroup, new("43f278bc-0f8a-46d0-8b31-9a23e615d713"), "LONGTHREADARCHCLASSLOWERTHRESHOLD"),
        (CpuGroup, new("447235c7-6a8d-4cc0-8e24-9eaf70b96e2b"), "CPPERF"),
        (CpuGroup, new("447235c7-6a8d-4cc0-8e24-9eaf70b96e2c"), "CPPERF1"),
        (CpuGroup, new("45bcc044-d885-43e2-8605-ee0ec6e96b59"), "PERFBOOSTPOL"),
        (CpuGroup, new("465e1f50-b610-473a-ab58-00d1077dc418"), "PERFINCPOL"),
        (CpuGroup, new("465e1f50-b610-473a-ab58-00d1077dc419"), "PERFINCPOL1"),
        (CpuGroup, new("4b70f900-cdd9-4e66-aa26-ae8417f98173"), "LATENCYHINTEPP"),
        (CpuGroup, new("4b70f900-cdd9-4e66-aa26-ae8417f98174"), "LATENCYHINTEPP1"),
        (CpuGroup, new("4b70f900-cdd9-4e66-aa26-ae8417f98175"), "LATENCYHINTEPP2"),
        (CpuGroup, new("4b92d758-5a24-4851-a470-815d78aee119"), "IDLEDEMOTE"),
        (CpuGroup, new("4bdaf4e9-d103-46d7-a5f0-6280121616ef"), "CPDISTRIBUTION"),
        (CpuGroup, new("4d2b0152-7d5c-498b-88e2-34345392a2c5"), "PERFCHECK"),
        (CpuGroup, new("4e4450b3-6179-4e91-b8f1-5bb9938f81a1"), "PERFDUTYCYCLING"),
        (CpuGroup, new("53824d46-87bd-4739-aa1b-aa793fac36d6"), "SHORTTHREADARCHCLASSLOWERTHRESHOLD"),
        (CpuGroup, new("5ba7419a-295c-4b02-841b-66799388d6da"), "WPSMINEFFICIENCYTHRESHOLD"),
        (CpuGroup, new("5d76a2ca-e8c0-402f-a133-2158492d58ad"), "IDLEDISABLE"),
        (CpuGroup, new("603fe9ce-8d01-4b48-a968-1d706c28fd5c"), "RESOURCEPRIORITY"),
        (CpuGroup, new("603fe9ce-8d01-4b48-a968-1d706c28fd5d"), "RESOURCEPRIORITY1"),
        (CpuGroup, new("603fe9ce-8d01-4b48-a968-1d706c28fd5e"), "RESOURCEPRIORITY2"),
        (CpuGroup, new("60fbe21b-efd9-49f2-b066-8674d8e9f423"), "HETEROCONTAINMENTPOLICY"),
        (CpuGroup, new("616cdaa5-695e-4545-97ad-97dc2d1bdd88"), "LATENCYHINTUNPARK"),
        (CpuGroup, new("616cdaa5-695e-4545-97ad-97dc2d1bdd89"), "LATENCYHINTUNPARK1"),
        (CpuGroup, new("619b7505-003b-4e82-b7a6-4dd29c300971"), "LATENCYHINTPERF"),
        (CpuGroup, new("619b7505-003b-4e82-b7a6-4dd29c300972"), "LATENCYHINTPERF1"),
        (CpuGroup, new("619b7505-003b-4e82-b7a6-4dd29c300973"), "LATENCYHINTPERF2"),
        (CpuGroup, new("64fcee6b-5b1f-45a4-a76a-19b2c36ee290"), "HETEROCONTAINMENTINCREASETIME"),
        (CpuGroup, new("6788488b-1b90-4d11-8fa7-973e470dff47"), "HETEROHYBRIDCONTAINMENTTHRESHOLD"),
        (CpuGroup, new("69439b22-221b-4830-bd34-f7bcece24583"), "HETEROEFFICIENCYCONTAINMENTTHRESHOLD"),
        (CpuGroup, new("6c2993b0-8f48-481f-bcc6-00dd2742aa06"), "IDLESCALING"),
        (CpuGroup, new("6ece9e1f-b6dd-42bf-b1b7-5a512b10c092"), "HETEROCONTAINMENTEFFICIENCYIMPUTILTHRESHOLD"),
        (CpuGroup, new("6ff13aeb-7897-4356-9999-dd9930af065f"), "HETEROCONTAINMENTDECREASETIME"),
        (CpuGroup, new("71021b41-c749-4d21-be74-a00f335d582b"), "CPDECREASEPOL"),
        (CpuGroup, new("75b0ae3f-bce0-45a7-8c89-c9611c25e100"), "PROCFREQMAX"),
        (CpuGroup, new("75b0ae3f-bce0-45a7-8c89-c9611c25e101"), "PROCFREQMAX1"),
        (CpuGroup, new("75b0ae3f-bce0-45a7-8c89-c9611c25e102"), "PROCFREQMAX2"),
        (CpuGroup, new("7b224883-b3cc-4d79-819f-8374152cbe7c"), "IDLEPROMOTE"),
        (CpuGroup, new("7d24baa7-0b84-480f-840c-1b0743c00f5f"), "PERFHISTORY"),
        (CpuGroup, new("7d24baa7-0b84-480f-840c-1b0743c00f60"), "PERFHISTORY1"),
        (CpuGroup, new("7f2492b6-60b1-45e5-ae55-773f8cd5caec"), "HETERODECREASETIME"),
        (CpuGroup, new("7f2f5cfa-f10c-4823-b5e1-e93ae85f46b5"), "HETEROPOLICY"),
        (CpuGroup, new("828423eb-8662-4344-90f7-52bf15870f5a"), "SHORTTHREADARCHCLASSUPPERTHRESHOLD"),
        (CpuGroup, new("893dee8e-2bef-41e0-89c6-b55d0929964c"), "PROCTHROTTLEMIN"),
        (CpuGroup, new("893dee8e-2bef-41e0-89c6-b55d0929964d"), "PROCTHROTTLEMIN1"),
        (CpuGroup, new("893dee8e-2bef-41e0-89c6-b55d0929964e"), "PROCTHROTTLEMIN2"),
        (CpuGroup, new("8baa4a8a-14c6-4451-8e8b-14bdbd197537"), "PERFAUTONOMOUS"),
        (CpuGroup, new("93b8b6dc-0698-4d1c-9ee4-0644e900c85d"), "SCHEDPOLICY"),
        (CpuGroup, new("943c8cb6-6f93-4227-ad87-e9a3feec08d1"), "CPOVERUTIL"),
        (CpuGroup, new("94d3a615-a899-4ac5-ae2b-e4d8f634367f"), "SYSCOOLPOL"),
        (CpuGroup, new("97cfac41-2217-47eb-992d-618b1977c907"), "SOFTPARKLATENCY"),
        (CpuGroup, new("984cf492-3bed-4488-a8f9-4286c97bf5aa"), "PERFINCTIME"),
        (CpuGroup, new("984cf492-3bed-4488-a8f9-4286c97bf5ab"), "PERFINCTIME1"),
        (CpuGroup, new("9943e905-9a30-4ec1-9b99-44dd3b76f7a2"), "IDLESTATEMAX"),
        (CpuGroup, new("b000397d-9b0b-483d-98c9-692a6060cfbf"), "HETEROINCREASETHRESHOLD"),
        (CpuGroup, new("b000397d-9b0b-483d-98c9-692a6060cfc0"), "HETEROINCREASETHRESHOLD1"),
        (CpuGroup, new("b0deaf6b-59c0-4523-8a45-ca7f40244114"), "MODULEUNPARKPOLICY"),
        (CpuGroup, new("b28a6829-c5f7-444e-8f61-10e24e85c532"), "SMTUNPARKPOLICY"),
        (CpuGroup, new("b669a5e9-7b1d-4132-baaa-49190abcfeb6"), "COMPLEXUNPARKPOLICY"),
        (CpuGroup, new("bae08b81-2d5e-4688-ad6a-13243356654b"), "SHORTSCHEDPOLICY"),
        (CpuGroup, new("bc5038f7-23e0-4960-96da-33abaf5935ec"), "PROCTHROTTLEMAX"),
        (CpuGroup, new("bc5038f7-23e0-4960-96da-33abaf5935ed"), "PROCTHROTTLEMAX1"),
        (CpuGroup, new("bc5038f7-23e0-4960-96da-33abaf5935ee"), "PROCTHROTTLEMAX2"),
        (CpuGroup, new("be337238-0d82-4146-a960-4f3749d470c7"), "PERFBOOSTMODE"),
        (CpuGroup, new("bf903d33-9d24-49d3-a468-e65e0325046a"), "LONGTHREADARCHCLASSUPPERTHRESHOLD"),
        (CpuGroup, new("c4581c31-89ab-4597-8e2b-9c9cab440e6b"), "IDLECHECK"),
        (CpuGroup, new("c7be0679-2817-4d69-9d02-519a537ed0c6"), "CPINCREASEPOL"),
        (CpuGroup, new("cfeda3d0-7697-4566-a922-a9086cd49dfa"), "PERFAUTONOMOUSWINDOW"),
        (CpuGroup, new("d8edeb9b-95cf-4f95-a73c-b061973693c8"), "PERFDECTIME"),
        (CpuGroup, new("d8edeb9b-95cf-4f95-a73c-b061973693c9"), "PERFDECTIME1"),
        (CpuGroup, new("d92998c2-6a48-49ca-85d4-8cceec294570"), "SHORTTHREADRUNTIMETHRESHOLD"),
        (CpuGroup, new("dfd10d17-d5eb-45dd-877a-9a34ddd15c82"), "CPDECREASETIME"),
        (CpuGroup, new("e0007330-f589-42ed-a401-5ddb10e785d3"), "DISTRIBUTEUTIL"),
        (CpuGroup, new("ea062031-0e34-4ff1-9b6d-eb1059334028"), "CPMAXCORES"),
        (CpuGroup, new("ea062031-0e34-4ff1-9b6d-eb1059334029"), "CPMAXCORES1"),
        (CpuGroup, new("f735a673-2066-4f80-a0c5-ddee0cf1bf5d"), "CPHEADROOM"),
        (CpuGroup, new("f8861c27-95e7-475c-865b-13c0cb3f9d6b"), "HETERODECREASETHRESHOLD"),
        (CpuGroup, new("f8861c27-95e7-475c-865b-13c0cb3f9d6c"), "HETERODECREASETHRESHOLD1"),
        (CpuGroup, new("fddc842b-8364-4edc-94cf-c17f60de1c80"), "HETEROCLASS0FLOORPERF"),
        (DisplayGroup, new("17aaa29b-8b43-4b94-aafe-35f64daaf1ee"), "VIDEODIM"),
        (DisplayGroup, new("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e"), "VIDEOIDLE"),
        (DisplayGroup, new("684c3e69-a4f7-4014-8754-d45179a56167"), "ADVANCEDCOLORQUALITYBIAS"),
        (DisplayGroup, new("8ec4b3a5-6868-48c2-be75-4f3044be88a7"), "VIDEOCONLOCK"),
        (DisplayGroup, new("90959d22-d6a1-49b9-af93-bce885ad335b"), "VIDEOADAPT"),
        (DisplayGroup, new("a9ceb8da-cd46-44fb-a98b-02af69de4623"), "ALLOWDISPLAY"),
        (DisplayGroup, new("aded5e82-b909-4619-9949-f5d71dac0bcb"), "VIDEONORMALLEVEL"),
        (DisplayGroup, new("fbd9aa66-9553-4097-ba44-ed6e9d65eab8"), "ADAPTBRIGHT"),
        (BatteryGroup, new("5dbb7c9f-38e9-40d2-9749-4f8a0e9f640f"), "BATFLAGSCRIT"),
        (BatteryGroup, new("637ea02f-bbcb-4015-8e2c-a1c7b9c0b546"), "BATACTIONCRIT"),
        (BatteryGroup, new("8183ba9a-e910-48da-8769-14ae6dc1170a"), "BATLEVELLOW"),
        (BatteryGroup, new("9a66d8d7-4ff7-4ef9-b5a2-5a326ca2a469"), "BATLEVELCRIT"),
        (BatteryGroup, new("bcded951-187b-4d05-bccc-f7e51960c258"), "BATFLAGSLOW"),
        (BatteryGroup, new("d8742dcb-3e6a-4b3c-b3fe-374623cdcf06"), "BATACTIONLOW"),
    ];

    internal static string DescribePowerPlan()
    {
        if (!TryGetActiveScheme(out var scheme)) return "Active plan unavailable";
        string plan = scheme.ToString() switch
        {
            "a1841308-3541-4fab-bc81-f71556f20b4a" => "Power saver",
            "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c" => "High performance",
            "381b4222-f694-41f0-9685-ff5bb260df2e" => "Balanced",
            _ => "OEM or custom"
        };
        var sb = new StringBuilder($"Plan = {plan}\nRaw setting indexes (AC / battery), err = Windows status\n");
        foreach (var (groupId, settingId, alias) in ReportSettings)
        {
            var group = groupId;
            var setting = settingId;
            var ac = PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref group, ref setting, out var acValue);
            var dc = PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref group, ref setting, out var dcValue);
            if (ac == 2 && dc == 2) continue;
            sb.AppendLine($"{alias} = {Index(ac, acValue)} / {Index(dc, dcValue)}");
        }
        return sb.ToString();
        static string Index(uint status, uint value) => status == 0 ? value.ToString(System.Globalization.CultureInfo.InvariantCulture) : $"err {status}";
    }
}
