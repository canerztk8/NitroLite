using System.Globalization;
using System.Text.RegularExpressions;
using NitroLite.Core;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// Keeps the ten languages honest. English is the reference: every other language must carry every English
/// key, with the same placeholders, and no empty value. A gap here would show up as a half-translated window.
/// </summary>
public class LocalizationCatalogTests
{
    private static readonly Regex Placeholder = new(@"\{(\d+)(?:,(-?\d+))?(?::([^}]*))?\}", RegexOptions.Compiled);

    private static readonly string[] TranslatedLanguages = { "de", "es", "ru", "pt-BR", "pt-PT", "hi", "id", "zh" };

    private static IReadOnlyDictionary<string, string> English => Loc.LoadCatalog("en");

    private static string Placeholders(string text) =>
        string.Join("|", Placeholder.Matches(text)
            .Select(m => $"{m.Groups[1].Value},{m.Groups[2].Value},{m.Groups[3].Value}")
            .OrderBy(s => s, StringComparer.Ordinal));

    [Fact]
    public void EnglishCatalogueIsEmbeddedAndNotEmpty()
    {
        Assert.True(English.Count > 500, $"English catalogue has only {English.Count} entries");
    }

    [Fact]
    public void EverySupportedLanguageIsListedOnce()
    {
        Assert.Equal(10, Loc.Languages.Count);
        Assert.Equal(Loc.Languages.Count, Loc.Languages.Select(l => l.Code).Distinct().Count());
        Assert.Contains(Loc.Languages, l => l.Code == Loc.SourceLanguage);
        Assert.Contains(Loc.Languages, l => l.Code == Loc.DefaultLanguage);
        foreach (var language in Loc.Languages)
        {
            Assert.False(string.IsNullOrWhiteSpace(language.NativeName));
            Assert.False(string.IsNullOrWhiteSpace(language.Culture));
            Assert.True(Loc.IsSupported(language.Code));
        }
    }

    [Theory]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("ru")]
    [InlineData("pt-BR")]
    [InlineData("pt-PT")]
    [InlineData("hi")]
    [InlineData("id")]
    [InlineData("zh")]
    public void CatalogueCarriesEveryEnglishKey(string code)
    {
        var catalogue = Loc.LoadCatalog(code);
        Assert.NotEmpty(catalogue);

        var missing = English.Keys.Where(k => !catalogue.ContainsKey(k)).ToList();
        Assert.True(missing.Count == 0,
            $"{code} is missing {missing.Count} keys, first: {string.Join(" / ", missing.Take(5))}");

        var extra = catalogue.Keys.Where(k => !English.ContainsKey(k)).ToList();
        Assert.True(extra.Count == 0,
            $"{code} has {extra.Count} keys English does not, first: {string.Join(" / ", extra.Take(5))}");
    }

    [Theory]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("ru")]
    [InlineData("pt-BR")]
    [InlineData("pt-PT")]
    [InlineData("hi")]
    [InlineData("id")]
    [InlineData("zh")]
    public void CatalogueHasNoEmptyValue(string code)
    {
        var empty = Loc.LoadCatalog(code).Where(p => string.IsNullOrWhiteSpace(p.Value)).Select(p => p.Key).ToList();
        Assert.True(empty.Count == 0,
            $"{code} has {empty.Count} empty values, first: {string.Join(" / ", empty.Take(5))}");
    }

    [Theory]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("ru")]
    [InlineData("pt-BR")]
    [InlineData("pt-PT")]
    [InlineData("hi")]
    [InlineData("id")]
    [InlineData("zh")]
    public void CatalogueKeepsEveryPlaceholder(string code)
    {
        var broken = new List<string>();
        foreach (var (key, value) in Loc.LoadCatalog(code))
        {
            if (!English.TryGetValue(key, out var english)) continue;
            if (Placeholders(english) != Placeholders(value)) broken.Add($"{key} -> {value}");
        }

        Assert.True(broken.Count == 0,
            $"{code} has {broken.Count} placeholder mismatches, first: {string.Join(" / ", broken.Take(5))}");
    }

    [Fact]
    public void EveryTranslatedValueActuallyDiffersFromEnglishSomewhere()
    {
        // A catalogue that is a copy of the English file would pass every other test while translating nothing.
        foreach (var code in TranslatedLanguages)
        {
            var catalogue = Loc.LoadCatalog(code);
            var identical = catalogue.Count(p => English.TryGetValue(p.Key, out var en) && en == p.Value);
            Assert.True(identical < catalogue.Count / 4,
                $"{code} copies English for {identical} of {catalogue.Count} entries");
        }
    }

    [Fact]
    public void SetLanguageSwitchesTheTextAndRestoresTheSource()
    {
        var original = Loc.Language;
        try
        {
            Loc.SetLanguage("de");
            Assert.Equal("de", Loc.Language);
            Assert.Equal("Aus", Loc.T("Kapalı"));
            Assert.True(Loc.Has("Kapalı"));

            Loc.SetLanguage(Loc.SourceLanguage);
            Assert.Equal("Kapalı", Loc.T("Kapalı"));
            Assert.True(Loc.Has("anything at all"));
        }
        finally
        {
            Loc.SetLanguage(original);
        }
    }

    [Fact]
    public void UnknownLanguageFallsBackToEnglish()
    {
        var original = Loc.Language;
        try
        {
            Loc.SetLanguage("xx");
            Assert.Equal(Loc.DefaultLanguage, Loc.Language);
            Assert.Equal("Off", Loc.T("Kapalı"));
        }
        finally
        {
            Loc.SetLanguage(original);
        }
    }

    [Fact]
    public void ChineseNamesTurboAndEcoInChinese()
    {
        // The other languages keep the words Turbo and Eco. In Chinese the owner asked for them to read as words, like
        // the modes beside them (issue #18). One key per mode feeds the Modes page, the game profiles and the tray
        // menu, and the same name is what the game profile service and the log print, so both lookups are pinned.
        var original = Loc.Language;
        try
        {
            Loc.SetLanguage("zh");

            Assert.Equal("极速", Loc.T("Turbo"));
            Assert.Equal("极速", ModePolicy.DisplayName(OperatingMode.Turbo));
            Assert.Equal("节能", Loc.T("Eco"));
            Assert.Equal("节能", ModePolicy.DisplayName(OperatingMode.Eco));
        }
        finally
        {
            Loc.SetLanguage(original);
        }
    }

    [Fact]
    public void InterpolatedTextUsesTheTranslatedTemplate()
    {
        var original = Loc.Language;
        try
        {
            Loc.SetLanguage("en");
            // Real call sites: the percent sign moves in English, and the format specifier survives the lookup.
            Assert.Equal("NitroLite: Acer service not responding | CPU: 55%",
                Loc.T($"NitroLite: Acer servisi yanıt vermiyor | CPU: %{55.0:F0}"));
            Assert.Equal("Downloading update… 42%", Loc.T($"Güncelleme indiriliyor… %{42.0:F0}"));
            Assert.Equal("Custom fan speed: CPU 55%, GPU 60%.",
                Loc.T($"Özel fan hızı: CPU %{55}, GPU %{60}."));
        }
        finally
        {
            Loc.SetLanguage(original);
        }
    }

    [Fact]
    public void InterpolatedTextNeverThrowsOnABrokenTemplate()
    {
        // A template that cannot be formatted must never take the message away: the raw template comes back.
        var original = Loc.Language;
        try
        {
            Loc.SetLanguage("en");
            Assert.Equal("50% {0} {1}", Loc.Format("50% {0} {1}", new object?[] { 1 }, CultureInfo.InvariantCulture));
            Assert.Equal("", Loc.T(""));
        }
        finally
        {
            Loc.SetLanguage(original);
        }
    }

    [Fact]
    public void MissingKeyFallsBackToEnglishThenToTheSource()
    {
        var original = Loc.Language;
        try
        {
            // The source language has no catalogue of its own, so every lookup goes through English.
            Loc.SetLanguage(Loc.SourceLanguage);
            Assert.Equal("Off", Loc.Lookup("Kapalı"));
            Assert.Equal("a text no catalogue has", Loc.Lookup("a text no catalogue has"));

            // A complete catalogue answers from itself.
            Loc.SetLanguage("de");
            Assert.Equal("Aus", Loc.Lookup("Kapalı"));
        }
        finally
        {
            Loc.SetLanguage(original);
        }
    }

    [Fact]
    public void TryTReturnsNullInTheSourceLanguageAndATranslationElsewhere()
    {
        var original = Loc.Language;
        try
        {
            Loc.SetLanguage(Loc.SourceLanguage);
            Assert.Null(Loc.TryT("Kapalı"));

            Loc.SetLanguage("en");
            Assert.Equal("Off", Loc.TryT("Kapalı"));
            Assert.Null(Loc.TryT("a text no catalogue has"));
            Assert.Null(Loc.TryT(null));
            Assert.Null(Loc.TryT(""));
        }
        finally
        {
            Loc.SetLanguage(original);
        }
    }

    [Fact]
    public void PsDoublesApostrophesSoThePowerShellStringSurvives()
    {
        var original = Loc.Language;
        try
        {
            Loc.SetLanguage("en");
            Assert.Equal("the file''s path", Loc.Ps("the file's path"));
            Assert.Equal("no apostrophe", Loc.Ps("no apostrophe"));
        }
        finally
        {
            Loc.SetLanguage(original);
        }
    }

    [Theory]
    [InlineData("tr-TR", "tr")]
    [InlineData("en-US", "en")]
    [InlineData("de-DE", "de")]
    [InlineData("es-ES", "es")]
    [InlineData("ru-RU", "ru")]
    // Portuguese has two catalogues: Brazil reads its own, and every other region follows the European one.
    [InlineData("pt-BR", "pt-BR")]
    [InlineData("pt", "pt-BR")]
    [InlineData("pt-PT", "pt-PT")]
    [InlineData("pt-AO", "pt-PT")]
    [InlineData("pt-MZ", "pt-PT")]
    [InlineData("hi-IN", "hi")]
    [InlineData("id-ID", "id")]
    // The match is on the two-letter code: every Chinese display language starts in the Simplified Chinese catalogue.
    [InlineData("zh-CN", "zh")]
    [InlineData("zh-TW", "zh")]
    [InlineData("zh-HK", "zh")]
    [InlineData("ja-JP", "en")]
    [InlineData("fr-FR", "en")]
    public void DetectSystemLanguagePicksASupportedLanguageOrEnglish(string culture, string expected)
    {
        Assert.Equal(expected, Loc.DetectSystemLanguage(new CultureInfo(culture)));
    }

    [Fact]
    public void IsSupportedRejectsEmptyAndUnknownCodes()
    {
        Assert.False(Loc.IsSupported(null));
        Assert.False(Loc.IsSupported(""));
        Assert.False(Loc.IsSupported("   "));
        Assert.False(Loc.IsSupported("zz"));
        Assert.True(Loc.IsSupported("EN"));
    }

    [Theory]
    [InlineData("de", true, "en-US", "de")]
    [InlineData("EN", true, "tr-TR", "en")]
    [InlineData("hi", false, "de-DE", "hi")]
    [InlineData("pt-BR", false, "pt-PT", "pt-BR")]
    [InlineData("pt-pt", false, "pt-BR", "pt-PT")]
    public void ResolveStartupLanguage_KeepsAStoredChoice(
        string stored, bool freshInstall, string windowsCulture, string expected)
    {
        Assert.Equal(expected, Loc.ResolveStartupLanguage(stored, freshInstall, new CultureInfo(windowsCulture)));
    }

    [Theory]
    [InlineData("en-US", "en")]
    [InlineData("de-DE", "de")]
    [InlineData("ja-JP", "en")]
    public void ResolveStartupLanguage_FreshInstallFollowsWindows(string windowsCulture, string expected)
    {
        Assert.Equal(expected, Loc.ResolveStartupLanguage(null, freshInstall: true, new CultureInfo(windowsCulture)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("zz")]
    public void ResolveStartupLanguage_AnExistingFileWithoutAChoiceStaysTurkish(string? stored)
    {
        // A settings file written before v1.2 has no language field, and its user has been reading Turkish. The
        // Windows display language must not override that.
        Assert.Equal("tr", Loc.ResolveStartupLanguage(stored, freshInstall: false, new CultureInfo("en-US")));
    }

    [Theory]
    [InlineData("pt", "pt-BR", "pt-BR")]
    [InlineData("pt", "pt-PT", "pt-PT")]
    [InlineData("PT", "pt-AO", "pt-PT")]
    [InlineData("pt", "en-US", "pt-BR")]
    public void ResolveStartupLanguage_AStoredPtBecomesTheVariantWindowsUses(
        string stored, string windowsCulture, string expected)
    {
        // "pt" was the only Portuguese before the split. It is no longer a supported code, and an unsupported code in
        // an existing file means Turkish, so every Portuguese user would have changed language on the update.
        Assert.Equal(expected, Loc.ResolveStartupLanguage(stored, freshInstall: false, new CultureInfo(windowsCulture)));
    }

    [Theory]
    [InlineData("pt", "pt-BR", "pt-BR")]
    [InlineData("PT", "pt-PT", "pt-PT")]
    [InlineData("pt", "en-US", "pt-BR")]
    [InlineData("xx", "pt-BR", "tr")]
    public void AStoredPt_SurvivesTheSettingsCleanUpThatRunsBeforeTheStartupLanguageIsResolved(
        string stored, string windowsCulture, string expected)
    {
        // Normalize drops unsupported codes while the file is loaded or a backup restored. Dropping "pt" there would
        // leave nothing for ResolveStartupLanguage to map, and the app would open in Turkish.
        var settings = new AppSettings { Language = stored };
        settings.Normalize();

        Assert.Equal(expected,
            Loc.ResolveStartupLanguage(settings.Language, freshInstall: false, new CultureInfo(windowsCulture)));
    }

    [Fact]
    public void NoTranslationKeepsTheTurkishPercentOrder()
    {
        // Turkish writes "%80"; every translated language puts the sign after the number.
        foreach (var language in Loc.Languages.Where(l => l.Code != Loc.SourceLanguage))
        {
            Assert.DoesNotContain(Loc.LoadCatalog(language.Code).Values, v => Regex.IsMatch(v, @"%[\{\d]"));
        }
    }

    [Fact]
    public void TheTwoPortugueseCataloguesKeepTheirOwnVocabulary()
    {
        // The single catalogue mixed both variants in one window. These words exist in only one of them, so finding
        // one in the other file means a row was added to both without being translated twice.
        var brazilianOnly = new Regex(@"\b(arquivos?|tela|usuário|aplicativos?|salvar|compartilhar)\b", RegexOptions.IgnoreCase);
        var europeanOnly = new Regex(@"\b(ficheiros?|ecrã|utilizador|guardar|partilhar|registo)\b", RegexOptions.IgnoreCase);

        Assert.DoesNotContain(Loc.LoadCatalog("pt-PT").Values, v => brazilianOnly.IsMatch(v));
        Assert.DoesNotContain(Loc.LoadCatalog("pt-BR").Values, v => europeanOnly.IsMatch(v));
    }

    [Fact]
    public void ResolveStartupLanguage_IsStableAcrossLaunchesOnceStored()
    {
        // The bug this guards: a fresh English install wrote language:null, and the second launch then looked like a
        // pre-v1.2 file and switched to Turkish. Storing the resolved language breaks that loop.
        var first = Loc.ResolveStartupLanguage(null, freshInstall: true, new CultureInfo("en-US"));
        var second = Loc.ResolveStartupLanguage(first, freshInstall: false, new CultureInfo("en-US"));
        Assert.Equal("en", first);
        Assert.Equal("en", second);
    }

    [Fact]
    public void EveryCatalogueEntryIsReachableThroughTheLookup()
    {
        // Guards against a catalogue whose keys were normalised (trimmed, lower-cased) on the way in.
        var original = Loc.Language;
        try
        {
            foreach (var code in TranslatedLanguages)
            {
                Loc.SetLanguage(code);
                var catalogue = Loc.LoadCatalog(code);
                var unreachable = catalogue.Keys.Where(k => Loc.Lookup(k) != catalogue[k]).ToList();
                Assert.True(unreachable.Count == 0,
                    $"{code} has {unreachable.Count} unreachable keys, first: {string.Join(" / ", unreachable.Take(5))}");
            }
        }
        finally
        {
            Loc.SetLanguage(original);
        }
    }

    /// <summary>
    /// The three call sites whose template no catalogue carried, so every language fell back to the Turkish source:
    /// the partial-restore message, the Linux "not a game" warning (the catalogue only had the Windows <c>.exe</c>
    /// variant) and the Care Center read-back message, whose key was missing its closing parenthesis.
    /// </summary>
    private static readonly string[] CallSiteTemplates =
    {
        "Yedek kısmen geri yüklendi; yazılamayan bölümler: {0}",
        "'{0}' bir oyun değil ve sürekli çalıştığı için oyun modunu kalıcı olarak açık tutar.",
        "Care Center ayarı doğrulanamadı (okunan: {0})."
    };

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("ru")]
    [InlineData("pt-BR")]
    [InlineData("pt-PT")]
    [InlineData("hi")]
    [InlineData("id")]
    [InlineData("zh")]
    public void EveryCallSiteTemplateIsTranslatedInEveryCatalogue(string code)
    {
        var original = Loc.Language;
        try
        {
            Loc.SetLanguage(code);
            var catalogue = Loc.LoadCatalog(code);
            foreach (var template in CallSiteTemplates)
            {
                Assert.True(catalogue.TryGetValue(template, out var translated),
                    $"{code} has no entry for the call-site template: {template}");
                Assert.False(string.IsNullOrWhiteSpace(translated), $"{code} has an empty value for: {template}");
                Assert.NotEqual(template, translated);
                Assert.Equal(Placeholders(template), Placeholders(translated!));

                // The lookup the call site performs has to land on the translation, not on the Turkish source.
                Assert.Equal(translated, Loc.Lookup(template));
            }
        }
        finally
        {
            Loc.SetLanguage(original);
        }
    }

    [Fact]
    public void TheTruncatedCareCenterKeyIsGone()
    {
        // The key used to stop at "{0}" with no closing parenthesis, so the call site's "...{0})." never matched it.
        const string truncated = "Care Center ayarı doğrulanamadı (okunan: {0}";
        foreach (var code in new[] { "en", "de", "es", "ru", "pt-BR", "pt-PT", "hi", "id", "zh" })
        {
            Assert.False(Loc.LoadCatalog(code).ContainsKey(truncated), $"{code} still carries the truncated key");
        }
    }
}
