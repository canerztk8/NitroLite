using System.Globalization;

namespace NitroLite.Core.Hardware;

/// <summary>
/// Builds the "report this laptop on GitHub" link: the hardware report goes on the clipboard and the browser opens a
/// prefilled new-issue form for it.
/// </summary>
/// <remarks>
/// <para>
/// The report already existed as a text the user could copy and paste by hand. That is one step too many on a machine
/// whose owner does not know what to paste where, and a compatibility report that never arrives is a model that stays
/// unsupported. The link carries the report into the issue body so the owner only has to press Submit.
/// </para>
/// <para>
/// What it deliberately does <em>not</em> do is decide whether the body fits: browsers, terminals and proxies all cap
/// URL length somewhere between 2 000 and 8 192 characters and disagree about the exact point, so the body is cut to
/// <see cref="MaximumUrlLength"/>.
/// </para>
/// <para>
/// The cut is the marked part of the link, not the whole report: a report that does not fit is saved to a file whose
/// name the body names, in a note at the <em>top</em> where it is read before Submit rather than after it. The note used
/// to sit at the end and ask for a paste from the clipboard, and two issues (#19, #21) arrived cut anyway, because
/// nobody reads the last line of a report that looks finished. A file is also recoverable: the clipboard is gone once
/// the user copies anything else, and the report cannot be completed after the fact.
/// </para>
/// <para>
/// The title is built from the model code and the board name — public SMBIOS strings — and the body is the sanitised
/// report, which a test asserts contains no serial, UUID, user name or path. This type adds nothing of its own to
/// either, so it cannot be the place a private value leaks into a public issue.
/// </para>
/// </remarks>
public static class CompatibilityReportUrl
{
    /// <summary>
    /// The longest URL produced. 7 000 characters leaves room under the 8 192 limit Chromium and Windows use, and
    /// escaping already triples every newline, so the raw body that fits is roughly 2 300 characters.
    /// </summary>
    public const int MaximumUrlLength = 7000;

    /// <summary>Longest title kept. GitHub truncates the title field itself, but a cut here is predictable.</summary>
    public const int MaximumTitleLength = 120;

    /// <summary>Longest model-code stem kept in the saved report's file name.</summary>
    public const int MaximumFileStemLength = 24;

    /// <summary>The prefilled new-issue form for this repository.</summary>
    public static string NewIssueUrl => UpdateService.NewIssueUrl;

    /// <summary>
    /// The note that opens a cut body. <paramref name="fileName"/> is the report NitroLite saved beside the log; when
    /// it is empty (the save failed, or a caller has no file to offer) the note points at the clipboard instead,
    /// which is the older path and still carries the whole report.
    /// </summary>
    /// <remarks>
    /// First line, in bold, before anything a reader could mistake for the whole report — the note this replaced sat
    /// at the end and was read by nobody. Written in English like the report itself.
    /// </remarks>
    public static string CutNote(string? fileName)
    {
        var name = Clean(fileName);
        var where = name.Length == 0
            ? "The whole report is on your clipboard: select what follows and paste over it."
            : $"NitroLite saved the whole report and, when available, the end of the application log as **{name}** in its data folder and opened that folder: attach"
              + " that file to this issue, or ask for it by name.";

        return "> **Before you submit:** the hardware report is longer than a new-issue link can carry. " + where
               + " What follows is a summary and the beginning of the same report.";
    }

    /// <summary>
    /// <c>hardware-report-AN515-53-20261211-1358.md</c>: the model code says which machine the file belongs to, and
    /// the stamp keeps two runs apart. Only letters, digits and dashes of the model survive, so the name is a file name
    /// on every file system.
    /// </summary>
    public static string ReportFileName(string? model, DateTimeOffset now)
    {
        var stem = new string(Clean(model).Where(c => char.IsAsciiLetterOrDigit(c) || c == '-').ToArray());
        while (stem.Contains("--", StringComparison.Ordinal)) stem = stem.Replace("--", "-", StringComparison.Ordinal);
        stem = stem.Trim('-');
        if (stem.Length == 0) stem = "machine";
        if (stem.Length > MaximumFileStemLength) stem = stem[..MaximumFileStemLength].TrimEnd('-');
        return $"hardware-report-{stem}-{now:yyyyMMdd-HHmm}.md";
    }

    /// <summary>
    /// True when the report reaches the issue whole. A caller checks this before saving a file, so a report that fits
    /// leaves no attachment behind.
    /// </summary>
    public static bool FitsInLink(string? model, string? board, string? report)
    {
        var body = Clean(SanitizeReport(report));
        return Uri.EscapeDataString(body).Length <= Budget(model, board);
    }

    /// <summary>
    /// <c>[Compatibility] AN16-61 (EV9_SKF)</c>, or <c>[Compatibility] AN16-61</c> when the board name is unknown.
    /// </summary>
    public static string BuildTitle(string? model, string? board)
    {
        var modelText = Clean(model);
        var boardText = Clean(board);

        var title = modelText.Length == 0
            ? boardText.Length == 0 ? "[Compatibility]" : $"[Compatibility] ({boardText})"
            : boardText.Length == 0 ? $"[Compatibility] {modelText}" : $"[Compatibility] {modelText} ({boardText})";

        return title.Length <= MaximumTitleLength
            ? title
            : title[..MaximumTitleLength].TrimEnd();
    }

    /// <summary>
    /// The URL for a new issue carrying <paramref name="report"/> as its body. A body that would push the escaped URL
    /// past <see cref="MaximumUrlLength"/> is cut on a line boundary — never halfway through a table row — and gets
    /// <see cref="CutNote"/> in front of it, naming <paramref name="fileName"/> when the caller saved the report.
    /// </summary>
    public static string Build(string? model, string? board, string? report, string? fileName = null)
    {
        var prefix = Prefix(model, board);
        var budget = MaximumUrlLength - prefix.Length;
        var body = Clean(SanitizeReport(report));

        if (body.Length == 0) return prefix;

        var escaped = Uri.EscapeDataString(body);
        if (escaped.Length <= budget) return prefix + escaped;

        // The note leads the body, so it is counted first: a cut that dropped it would leave the reader with a report
        // that looks finished, which is the failure this note exists to prevent. The summary follows it, so the facts a
        // maintainer reads first survive however little of the report is left.
        var note = CutNote(fileName);
        var summary = BuildSummary(body);

        // The summary may spend a third of the link at most: the rest is the report itself, which must not be crowded
        // out by a long list of unconfirmed controls.
        var summaryBudget = budget / 3;
        if (Uri.EscapeDataString(summary).Length > summaryBudget)
            summary = summary[..LongestLinePrefixThatFits(summary, summaryBudget)].TrimEnd();
        if (summary == "### Summary") summary = "";
        var head = summary.Length == 0 ? note + "\n\n" : note + "\n\n" + summary + "\n\n";
        var room = budget - Uri.EscapeDataString(head).Length;
        if (room <= 0) return prefix + Uri.EscapeDataString(Fit(note, budget));

        var kept = LongestLinePrefixThatFits(body, room);
        return prefix + Uri.EscapeDataString(head + body[..kept].TrimEnd());
    }

    private const int MaximumSummaryValueLength = 160;
    private const int MaximumSummaryListItems = 8;

    /// <summary>
    /// A short <c>### Summary</c> block of the facts a maintainer reads first, picked out of the report by key: model,
    /// board, BIOS, versions, the profile match, the backend state, the capabilities that are not Supported, the
    /// runtime verification and the unconfirmed controls. A key the report does not have is left out, and a report with
    /// none of them gives an empty string. Reads the Windows tables (<c>| Key | value |</c>) and the Linux list
    /// (<c>- Key: value</c>) alike.
    /// </summary>
    public static string BuildSummary(string? report)
    {
        var text = Clean(SanitizeReport(report));
        if (text.Length == 0) return "";

        var lines = text.Split('\n');
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        var unsupported = new List<string>();
        var unknown = new List<string>();
        var unconfirmed = new List<string>();
        var inCapabilities = false;
        var inUnconfirmed = false;

        foreach (var raw in lines)
        {
            var line = raw.Trim();

            if (inUnconfirmed)
            {
                if (line.StartsWith("- ", StringComparison.Ordinal))
                {
                    unconfirmed.Add(SummaryValue(line[2..]));
                    continue;
                }

                if (line.Length == 0 && unconfirmed.Count == 0) continue;
                inUnconfirmed = false;
            }

            if (line.StartsWith("**Unconfirmed controls", StringComparison.Ordinal))
            {
                inUnconfirmed = true;
                continue;
            }

            if (line.StartsWith('|'))
            {
                var cells = SplitRow(line);
                if (cells.Count == 0 || cells[0].StartsWith("---", StringComparison.Ordinal)) continue;

                if (cells.Count >= 3 && cells[0] == "Capability" && cells[1] == "Outcome")
                {
                    inCapabilities = true;
                    continue;
                }

                if (inCapabilities && cells.Count >= 3)
                {
                    if (cells[1] == "Unsupported") unsupported.Add(cells[0]);
                    else if (cells[1] == "Unknown") unknown.Add(cells[0]);
                    continue;
                }

                inCapabilities = false;
                if (cells.Count >= 2 && cells[1].Length > 0) fields.TryAdd(cells[0], cells[1]);
            }
            else
            {
                inCapabilities = false; // a line that is not a table row ends the capability table
                if (line.StartsWith("- ", StringComparison.Ordinal))
                {
                    var colon = line.IndexOf(": ", StringComparison.Ordinal);
                    if (colon > 2) fields.TryAdd(line[2..colon], line[(colon + 2)..].Trim());
                }
            }
        }

        var summary = new List<string>();
        void Field(string label, string key)
        {
            if (fields.TryGetValue(key, out var value) && value.Length > 0)
                summary.Add($"- {label}: {SummaryValue(value)}");
        }

        Field("Model", "Model");
        Field("Model code", "Model code");
        Field("Board", "Board");
        Field("BIOS", "BIOS");

        fields.TryGetValue("NitroLite", out var version);
        fields.TryGetValue("Windows", out var windows);
        var versions = string.Join(", ", new[]
        {
            string.IsNullOrEmpty(version) ? "" : $"NitroLite {version}",
            string.IsNullOrEmpty(windows) ? "" : $"Windows {windows}"
        }.Where(s => s.Length > 0));
        if (versions.Length > 0) summary.Add($"- Versions: {SummaryValue(versions)}");

        Field("Matched", "Matched");
        Field("Match evidence", "Match evidence");
        Field("State", "State");
        if (unsupported.Count > 0) summary.Add($"- Unsupported: {SummaryList(unsupported)}");
        if (unknown.Count > 0) summary.Add($"- Unknown: {SummaryList(unknown)}");
        Field("Runtime verification", "Runtime verification");

        if (unconfirmed.Count > 0)
        {
            summary.Add("- Unconfirmed controls:");
            summary.AddRange(unconfirmed.Take(MaximumSummaryListItems).Select(item => $"  - {item}"));
            if (unconfirmed.Count > MaximumSummaryListItems) summary.Add($"  - and {unconfirmed.Count - MaximumSummaryListItems} more");
        }

        return summary.Count == 0 ? "" : "### Summary\n\n" + string.Join("\n", summary);
    }

    /// <summary>The cells of a table row, trimmed, with <c>\|</c> kept as a pipe and <c>&lt;br&gt;</c> as a space.</summary>
    private static List<string> SplitRow(string row)
    {
        var cells = new List<string>();
        var current = new System.Text.StringBuilder();
        var inner = row.Trim().TrimStart('|');
        for (var i = 0; i < inner.Length; i++)
        {
            if (inner[i] == '\\' && i + 1 < inner.Length && inner[i + 1] == '|')
            {
                current.Append('|');
                i++;
            }
            else if (inner[i] == '|')
            {
                cells.Add(current.ToString().Trim());
                current.Clear();
            }
            else
            {
                current.Append(inner[i]);
            }
        }

        if (current.ToString().Trim().Length > 0) cells.Add(current.ToString().Trim());
        return cells.Select(c => c.Replace("<br>", " ", StringComparison.Ordinal)).ToList();
    }

    private static string SummaryValue(string value)
    {
        var text = value.Trim();
        return text.Length <= MaximumSummaryValueLength ? text : text[..MaximumSummaryValueLength].TrimEnd() + "...";
    }

    private static string SummaryList(List<string> items) =>
        SummaryValue(string.Join(", ", items.Take(MaximumSummaryListItems))
                     + (items.Count > MaximumSummaryListItems ? $" (+{items.Count - MaximumSummaryListItems})" : ""));

    /// <summary>The new-issue form and title, up to the point the escaped body begins.</summary>
    private static string Prefix(string? model, string? board) =>
        $"{NewIssueUrl}?title={Uri.EscapeDataString(BuildTitle(model, board))}&body=";

    /// <summary>What the escaped body may spend: the whole link minus the form, the title and the <c>body=</c> key.</summary>
    private static int Budget(string? model, string? board) =>
        MaximumUrlLength - Prefix(model, board).Length;

    /// <summary>
    /// The longest prefix of <paramref name="text"/> that fits <paramref name="budget"/> and ends a line, so a cut
    /// never leaves half a table row in an issue — issue #21 arrived with <c>| unnamed vendor | 0xDEED:0xFEED |</c>
    /// as the last line. A body with no newline at all falls back to the character boundary.
    /// </summary>
    private static int LongestLinePrefixThatFits(string text, int budget)
    {
        var kept = LongestPrefixThatFits(text, budget);
        if (kept <= 0) return 0;

        var newline = text.LastIndexOf('\n', kept - 1);
        return newline >= 0 ? newline : kept;
    }

    /// <summary>
    /// The longest prefix of <paramref name="text"/> whose escaped form fits in <paramref name="budget"/> characters,
    /// never splitting a surrogate pair. Binary search because escaping is monotone: a longer prefix never escapes to
    /// a shorter string.
    /// </summary>
    private static int LongestPrefixThatFits(string text, int budget)
    {
        int low = 0;
        int high = text.Length;

        while (low < high)
        {
            int middle = low + ((high - low + 1) / 2);
            if (LengthOfPrefix(text, middle) <= budget) low = middle;
            else high = middle - 1;
        }

        // A cut between the two halves of a surrogate pair would leave a lone half in the text, and EscapeDataString
        // renders that as a replacement character in the issue.
        if (low > 0 && low < text.Length && char.IsHighSurrogate(text[low - 1])) low--;
        return low;
    }

    /// <summary>What <paramref name="length"/> characters of <paramref name="text"/> cost once escaped.</summary>
    private static int LengthOfPrefix(string text, int length) =>
        Uri.EscapeDataString(length >= text.Length ? text : text[..length]).Length;

    /// <summary>A text shortened until it fits, used for the degenerate case where only the note fits.</summary>
    private static string Fit(string text, int budget)
    {
        if (budget <= 0) return "";
        var kept = LongestPrefixThatFits(text, budget);
        return kept >= text.Length ? text : text[..kept];
    }

    /// <summary>
    /// One line of text with the whitespace a paste can carry: CRLF becomes LF, and a lone CR becomes LF, so the
    /// escaped body has one newline per line rather than two.
    /// </summary>
    private static string Clean(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var text = value.Replace("\r\n", "\n").Replace('\r', '\n');
        return text.Trim();
    }

    /// <summary>
    /// The URL for a new issue that carries a Linux capture. The capture is a file of a thousand lines and too long for
    /// a URL, so the body says which file to attach and gives the few facts a maintainer reads first; GitHub takes the
    /// file itself by drag and drop.
    /// </summary>
    public static string BuildLinuxCapture(string? model, string? board, string fileName, string? summary)
    {
        var title = BuildTitle(model, board).Replace("[Compatibility]", "[Linux capture]", StringComparison.Ordinal);
        var body =
            $"Please drag **{Clean(fileName)}** into this box to attach it. It is in the folder NitroLite just opened." +
            "\n\nThe capture only records what NitroLite reads; it contains no serial numbers, host name or user name." +
            (string.IsNullOrWhiteSpace(summary) ? "" : "\n\n" + Clean(SanitizeReport(summary)));

        var prefix = $"{NewIssueUrl}?title={Uri.EscapeDataString(title)}&labels=linux&body=";
        var budget = MaximumUrlLength - prefix.Length;
        return prefix + Uri.EscapeDataString(Fit(body, budget));
    }

    /// <summary>
    /// The report as it may leave the machine: user profile folders and the machine name replaced by
    /// <see cref="Redaction.Scrub"/>. <see cref="Build"/> applies it to the body itself; a caller that also puts the
    /// report on the clipboard passes it through this first, so the clipboard and the issue carry the same text.
    /// </summary>
    /// <remarks>
    /// The Windows report is built to contain no path or name, and the Linux one is scrubbed where it is built, but this
    /// link is the last step before a public issue, so it does not rely on either.
    /// </remarks>
    public static string SanitizeReport(string? report) => Redaction.Scrub(report);

    /// <summary>For a log line: how long the link turned out, without printing the report again.</summary>
    public static string DescribeLength(string url) =>
        string.Create(CultureInfo.InvariantCulture, $"length {url.Length} of {MaximumUrlLength}");

    /// <summary>True when <paramref name="url"/> is a link this builder could have produced.</summary>
    public static bool IsCompatibilityUrl(string? url) =>
        !string.IsNullOrEmpty(url) &&
        url.Length <= MaximumUrlLength &&
        url.StartsWith(NewIssueUrl, StringComparison.Ordinal) &&
        url.Contains("?title=", StringComparison.Ordinal) &&
        UpdateService.IsSafeHttpsUrl(url);

    /// <summary>
    /// Fragments a compatibility link must never contain. Declared here so the test asserts against the same list the
    /// builder promises, rather than a second copy that could drift.
    /// </summary>
    public static IReadOnlyList<string> ForbiddenFragments { get; } = new[]
    {
        "SerialNumber",
        "serial=",
        "UserName",
        "C:\\Users\\",
        "/home/"
    };
}
