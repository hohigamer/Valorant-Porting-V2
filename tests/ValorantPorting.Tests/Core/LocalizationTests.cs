using System.Globalization;
using System.Text.RegularExpressions;
using ValorantPorting.Core.Localization;
using ValorantPorting.Core.Models;

namespace ValorantPorting.Tests.Core;

public sealed class LocalizationTests
{
    public static TheoryData<EAppLanguage> Translations() => new(Enum.GetValues<EAppLanguage>().Where(l => l != EAppLanguage.English));

    private static string[] Placeholders(string text) =>
        Regex.Matches(text, @"\{(\d+)(?:[,:][^}]*)?\}").Select(m => m.Groups[1].Value).Distinct().Order().ToArray();

    [Fact]
    public void English_has_texts()
    {
        Assert.True(LocalizationManager.Keys.Count() > 100);
        Assert.All(LocalizationManager.Keys, key => Assert.False(string.IsNullOrWhiteSpace(LocalizationManager.Get(key, EAppLanguage.English)), key));
    }

    [Theory]
    [MemberData(nameof(Translations))]
    public void Every_translation_is_complete_and_keeps_the_placeholders(EAppLanguage language)
    {
        var problems = new List<string>();
        foreach (var key in LocalizationManager.Keys)
        {
            var english = LocalizationManager.Get(key, EAppLanguage.English);
            var text = LocalizationManager.Translation(key, language);
            if (string.IsNullOrWhiteSpace(text)) problems.Add($"{key}: missing");
            else if (!Placeholders(english).SequenceEqual(Placeholders(text))) problems.Add($"{key}: placeholders differ");
        }

        Assert.Empty(problems);
    }

    [Theory]
    [MemberData(nameof(Translations))]
    public void Every_text_formats_without_error(EAppLanguage language)
    {
        var args = Enumerable.Range(0, 10).Select(i => (object)i).ToArray();
        foreach (var key in LocalizationManager.Keys)
        {
            var text = LocalizationManager.Get(key, language);
            if (Placeholders(text).Length > 0) _ = string.Format(CultureInfo.InvariantCulture, text, args);
        }
    }

    [Fact]
    public void Unknown_keys_fall_back_to_the_key()
    {
        Assert.Equal("NoSuchKey", LocalizationManager.Get("NoSuchKey", EAppLanguage.French));
        Assert.Null(LocalizationManager.Translation("NoSuchKey", EAppLanguage.English));
    }

    [Fact]
    public void Every_language_has_a_culture() =>
        Assert.All(Enum.GetValues<EAppLanguage>(), language => Assert.NotNull(CultureInfo.GetCultureInfo(LocalizationManager.Code(language))));
}
