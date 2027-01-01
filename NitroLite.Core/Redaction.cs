using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NitroLite.Core;

/// <summary>
/// Removes the two things a log or a diagnostics archive must not carry: the name of the user's profile folder and
/// the name of the machine.
/// </summary>
/// <remarks>
/// <para>
/// A log line is written for the person debugging the app, and it is also the file a user attaches to a public issue.
/// A path such as <c>C:\Users\caner\AppData\Local\NitroLite\settings.json</c> names its owner, and a machine name
/// names the machine on a network. Neither is needed to diagnose anything: the app's own folder is the interesting
/// part, and it survives the substitution.
/// </para>
/// <para>
/// The substitution is deliberately conservative. Only the profile segment is replaced, so the rest of the path stays
/// readable, and the machine name is only replaced when it is long enough to be a name rather than a coincidence —
/// a machine called <c>PC</c> would otherwise turn every occurrence of those two letters into a placeholder. The
/// name is also replaced only where it stands as a word of its own: a machine called <c>ace</c> leaves <c>Racer</c>
/// and <c>acer_wmi</c> alone, where a plain replace turned them into paths nothing could open.
/// </para>
/// </remarks>
public static partial class Redaction
{
    /// <summary>What a user profile folder becomes.</summary>
    public const string UserPlaceholder = "<user>";

    /// <summary>What the machine name becomes.</summary>
    public const string MachinePlaceholder = "<machine>";

    /// <summary>
    /// Shortest machine name that is replaced. A two-letter name matches too much text to be worth the risk of
    /// mangling a log line.
    /// </summary>
    private const int MinimumMachineNameLength = 3;

    /// <summary>
    /// <c>C:\Users\name</c>, <c>C:/Users/name</c> or the JSON-escaped <c>C:\\Users\\name</c>, keeping the drive and
    /// the <c>Users</c> segment.
    /// <para>
    /// The name runs up to the next character a folder name cannot contain (<c>\ / : * ? " &lt; &gt; |</c> or a line
    /// break), not up to the next space: a profile called <c>John Smith</c> used to come out as <c>&lt;user&gt; Smith</c>.
    /// An apostrophe is part of the name (<c>O'Brien</c>) unless it is followed by a space, punctuation or the end of
    /// the text, which is how a quoted path such as <c>'C:\Users\name'</c> closes. Running a little too far on a bare
    /// profile path followed by prose is the accepted cost: the line loses a few words, the name never leaks.
    /// </para>
    /// <para>
    /// A JSON <c>\uXXXX</c> escape is part of the name too. The settings file is written with the default encoder,
    /// which stores every non-ASCII letter that way: <c>C:\Users\Çağrı</c> is on disk as
    /// <c>C:\\Users\\\u00C7a\u011Fr\u0131</c>, and stopping at the escape's backslash left the whole name in the
    /// diagnostics archive (and half of <c>Güneş</c>).
    /// </para>
    /// </summary>
    [GeneratedRegex(@"(?<drive>[A-Za-z]:(?:\\{1,2}|/)Users(?:\\{1,2}|/))(?:\\u[0-9A-Fa-f]{4}|[^\\/:*?""<>|\r\n']|'(?![\s,;:.)\]}]|$))+", RegexOptions.IgnoreCase)]
    private static partial Regex WindowsProfile();

    /// <summary>
    /// <c>/home/name</c>, keeping the <c>/home</c> segment. A name with a space in it is taken whole only when a
    /// <c>/</c> follows it, so <c>/home/John Smith/.config</c> loses the whole name while a bare <c>/home/name</c>
    /// followed by prose keeps the prose.
    /// </summary>
    [GeneratedRegex(@"(?<root>/home/)(?:[^/\s""'<>]+(?: [^/\s""'<>]+)+(?=/)|[^/\s""'<>]+)")]
    private static partial Regex UnixProfile();

    /// <summary><c>/Users/name</c> on macOS, which the Linux build can also be run from. Spaces as for /home.</summary>
    [GeneratedRegex(@"(?<root>/Users/)(?:[^/\s""'<>]+(?: [^/\s""'<>]+)+(?=/)|[^/\s""'<>]+)")]
    private static partial Regex MacProfile();

    /// <summary>
    /// For a text somebody else wrote, such as a system error message: on top of <see cref="Scrub(string?)"/>, paths
    /// and quoted values are removed. A path goes first and takes the rest of its line with it, because a name with
    /// spaces or an apostrophe has no end that can be found. A name that is neither quoted nor part of a path cannot
    /// be told from prose and stays: a text that may carry one is not to be kept at all.
    /// </summary>
    public static string ScrubFreeText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var result = Scrub(PathText().Replace(text, "<path>"));
        result = QuotedValue().Replace(result, m => LibraryName().IsMatch(m.Value[1..^1]) ? m.Value : "<redacted>");
        result = string.Join(' ', result.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return result.Length <= 300 ? result : result[..300] + "...";
    }

    /// <summary>Straight, curly and angle quotes. An apostrophe inside a word does not open or close one.</summary>
    [GeneratedRegex(@"(?<![A-Za-z])'.*?'(?![A-Za-z])|""[^""]*""|\u2018.*?\u2019(?![A-Za-z])|\u201C[^\u201D]*\u201D|\u201E[^\u201C\u201D]*[\u201C\u201D]|\u00AB[^\u00BB]*\u00BB")]
    private static partial Regex QuotedValue();

    [GeneratedRegex(@"^[A-Za-z0-9_.\-]+\.dll$")]
    private static partial Regex LibraryName();

    /// <summary>
    /// A drive or network path, or a Linux path that can name a person, up to the end of its line. /sys, /proc and
    /// /dev stay.
    /// </summary>
    [GeneratedRegex(@"(?:(?<![A-Za-z])[A-Za-z]:[\\/]|\\\\|/(?:home|root|media|mnt|tmp|Users|run/media)(?=/))[^\r\n""<>|]*")]
    private static partial Regex PathText();

    /// <summary>
    /// The text with every user profile folder and the machine name replaced. Null and empty pass through.
    /// </summary>
    public static string Scrub(string? text) => Scrub(text, CurrentUserName());

    internal static string Scrub(string? text, string? userName)
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;

        // Every path pattern is anchored on a separator: "C:\Users\", "/home/", "/Users/". A line with neither
        // character in it cannot contain a path, so the three regex passes are skipped for it. The machine and
        // account names need no separator ("account 'jdoe' rejected"), so they are always scrubbed.
        if (!text.Contains('\\') && !text.Contains('/')) return ScrubUserName(ScrubMachineName(text), userName);

        var result = WindowsProfile().Replace(text, "${drive}" + UserPlaceholder);
        result = UnixProfile().Replace(result, "${root}" + UserPlaceholder);
        result = MacProfile().Replace(result, "${root}" + UserPlaceholder);
        return ScrubUserName(ScrubMachineName(result), userName);
    }

    /// <summary>
    /// A JSON document with every string in it — values and property names — scrubbed as <see cref="Scrub"/> scrubs
    /// text, and written back out. Null and empty pass through.
    /// </summary>
    /// <remarks>
    /// The text form of a JSON file is the wrong thing to match against: the default encoder stores a non-ASCII name
    /// as <c>\uXXXX</c> escapes and every backslash doubled, and a machine name written that way never matches a plain
    /// replace. Parsing first means each string is matched in its decoded form, and writing it back through the
    /// serializer means the result is always valid JSON — a replacement can never cut an escape in half. Text that is
    /// not JSON at all (a half-written file) falls back to <see cref="Scrub"/>, which also understands the escapes.
    /// </remarks>
    public static string ScrubJson(string? json)
    {
        if (string.IsNullOrEmpty(json)) return json ?? string.Empty;

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });
        }
        catch (JsonException)
        {
            return Scrub(json);
        }

        if (root == null) return Scrub(json);

        try
        {
            return ScrubNode(root)?.ToJsonString(ScrubbedJsonOptions) ?? Scrub(json);
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException or ArgumentException)
        {
            // ArgumentException is a hand-edited file with the same property twice: the text is still scrubbed, as text.
            return Scrub(json);
        }
    }

    /// <summary>
    /// Indented, and with the relaxed encoder: the archive is read by a person, not embedded in a page, and the
    /// default encoder would print every placeholder as <c><user></c>.
    /// </summary>
    private static readonly JsonSerializerOptions ScrubbedJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>A scrubbed copy of <paramref name="node"/>; the original is left as it was.</summary>
    private static JsonNode? ScrubNode(JsonNode? node)
    {
        switch (node)
        {
            case null:
                return null;
            case JsonObject obj:
            {
                var copy = new JsonObject();
                foreach (var (name, value) in obj)
                {
                    var key = Scrub(name);
                    // Two names that scrub to the same text (two game paths under two profiles) must both survive:
                    // a duplicate key would throw, and dropping one would hide a setting from the person diagnosing.
                    var unique = key;
                    for (var i = 2; copy.ContainsKey(unique); i++) unique = $"{key} ({i})";
                    copy[unique] = ScrubNode(value);
                }
                return copy;
            }
            case JsonArray array:
            {
                var copy = new JsonArray();
                foreach (var item in array) copy.Add(ScrubNode(item));
                return copy;
            }
            case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                return JsonValue.Create(Scrub(value.GetValue<string>()));
            default:
                return node.DeepClone();
        }
    }

    /// <summary>
    /// The text with the machine name replaced. Separate from <see cref="Scrub"/> for a caller that has already
    /// scrubbed the paths and only needs the name gone.
    /// </summary>
    public static string ScrubMachineName(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;

        string machine;
        try
        {
            machine = Environment.MachineName;
        }
        catch
        {
            // A sandbox that refuses the query has no name to leak.
            return text;
        }

        return ScrubMachineName(text, machine);
    }

    /// <summary>
    /// The text with <paramref name="machineName"/> replaced by <see cref="MachinePlaceholder"/>, wherever it stands
    /// as a word of its own: whole word, case-insensitive, as for the account name. A plain replace turned a machine
    /// called <c>ace</c> into a broken path wherever those letters occurred (<c>Racer</c>, <c>Acer</c>,
    /// <c>acer_wmi</c>, <c>Surface</c>), and the paths in a log line are the ones a repair is replayed from.
    /// </summary>
    internal static string ScrubMachineName(string? text, string? machineName)
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;

        var machine = machineName?.Trim() ?? "";
        if (machine.Length < MinimumMachineNameLength || CommonMachineNames.Contains(machine)) return text;

        // Not inside a word, and not inside an existing placeholder.
        var pattern = @"(?<![\p{L}\p{N}_<])" + Regex.Escape(machine) + @"(?![\p{L}\p{N}_>])";
        return Regex.Replace(text, pattern, MachinePlaceholder, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <summary>
    /// Machine names that are ordinary words, brand names or folders every machine has. A name like that does not
    /// say whose machine it is, and replacing it would rewrite the Acer program folder, every <c>.sys</c> driver,
    /// <c>/sys</c>, <c>/dev</c> and <c>/home</c> for no privacy gain.
    /// </summary>
    private static readonly HashSet<string> CommonMachineNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "user", "admin", "administrator", "owner", "guest", "public", "default",
        "acer", "nitro", "predator", "windows", "system",
        "sys", "dev", "home", "tmp"
    };

    /// <summary>Shortest account name that is replaced: a one- or two-letter name would mangle ordinary words.</summary>
    private const int MinimumUserNameLength = 3;

    /// <summary>
    /// Account names that are ordinary words or brand names. Replacing them would mangle paths and model names
    /// ("Windows", "Predator") for no privacy gain.
    /// </summary>
    private static readonly HashSet<string> CommonUserNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "user", "admin", "administrator", "owner", "guest", "public", "default",
        "acer", "nitro", "predator", "windows", "system"
    };

    /// <summary>
    /// The text with the signed-in account name replaced by <see cref="UserPlaceholder"/>, wherever it stands alone:
    /// <c>DOMAIN\name</c>, <c>name@domain</c> and a bare name (for example in a quoted account). Whole word,
    /// case-insensitive. The path scrub only covers the profile folder, so a name in a message survived it.
    /// </summary>
    public static string ScrubUserName(string? text) => ScrubUserName(text, CurrentUserName());

    internal static string ScrubUserName(string? text, string? userName)
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
        if (userName == null || userName.Trim().Length < MinimumUserNameLength) return text;
        if (CommonUserNames.Contains(userName.Trim())) return text;

        // Not inside a word, and not inside an existing placeholder.
        var pattern = @"(?<![\p{L}\p{N}_<])" + Regex.Escape(userName.Trim()) + @"(?![\p{L}\p{N}_>])";
        return Regex.Replace(text, pattern, UserPlaceholder, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static string? CurrentUserName()
    {
        try
        {
            return Environment.UserName;
        }
        catch
        {
            return null;
        }
    }
}
