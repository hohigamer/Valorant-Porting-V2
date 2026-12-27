using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using ValorantPorting.Core.Models;

namespace ValorantPorting.Core.Localization;

/// <summary>
/// Interface texts. Every language is Languages/&lt;code&gt;.json, one text per key; English is the reference
/// that the others must translate completely.
/// </summary>
public static class LocalizationManager
{
    public static EAppLanguage ActiveLanguage { get; private set; } = EAppLanguage.English;

    // Read once per language, when first needed.
    private static readonly Lazy<IReadOnlyDictionary<string, string>>[] Tables =
        Enum.GetValues<EAppLanguage>().Select(language => new Lazy<IReadOnlyDictionary<string, string>>(() => Load(language))).ToArray();

    public static string Code(EAppLanguage language) => language switch
    {
        EAppLanguage.French => "fr-FR",
        EAppLanguage.German => "de-DE",
        EAppLanguage.Spanish => "es-ES",
        EAppLanguage.Italian => "it-IT",
        EAppLanguage.PortugueseBrazil => "pt-BR",
        _ => "en-US"
    };

    /// <summary>The Windows display language when the app has it, else English.</summary>
    public static EAppLanguage SystemLanguage =>
        Enum.GetValues<EAppLanguage>().FirstOrDefault(l => Code(l)[..2] == CultureInfo.InstalledUICulture.TwoLetterISOLanguageName, EAppLanguage.English);

    /// <summary>Every key, for the completeness check.</summary>
    public static IEnumerable<string> Keys => Table(EAppLanguage.English).Keys;

    /// <summary>The text of a key in a language, or null when that language does not have it.</summary>
    public static string? Translation(string key, EAppLanguage language)
    {
        if (!Table(EAppLanguage.English).ContainsKey(key)) return null;
        return Table(language).GetValueOrDefault(key);
    }

    private static IReadOnlyDictionary<string, string> Table(EAppLanguage language) => Tables[(int)language].Value;

    private static IReadOnlyDictionary<string, string> Load(EAppLanguage language)
    {
        using var stream = typeof(LocalizationManager).Assembly.GetManifestResourceStream($"ValorantPorting.Languages.{Code(language)}.json");
        return stream == null ? new Dictionary<string, string>()
            : JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? new Dictionary<string, string>();
    }

    /// <summary>Switches the language and culture of the app.</summary>
    /// <param name="publish">Receives every key and its text, for UI resources bound to them.</param>
    public static void Apply(EAppLanguage language, Action<string, string>? publish = null)
    {
        ActiveLanguage = language;
        var culture = new CultureInfo(Code(language));
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;

        if (publish is null) return;
        foreach (var key in Keys)
            publish(key, Get(key, language));
        LanguageChanged?.Invoke();
    }

    /// <summary>Raised after <see cref="Apply"/> so text set from code can be refreshed.</summary>
    public static event Action? LanguageChanged;

    // A text missing from a translation falls back to English rather than showing its key.
    public static string Get(string key, EAppLanguage? language = null) =>
        Translation(key, language ?? ActiveLanguage) ?? Translation(key, EAppLanguage.English) ?? key;

    public static string Format(string key, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);
}
