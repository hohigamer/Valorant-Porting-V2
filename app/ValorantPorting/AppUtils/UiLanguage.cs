using System.Windows;

namespace ValorantPorting.AppUtils;

public static class UiLanguage
{
    /// <summary>Switches the interface language, including the texts XAML binds as dynamic resources.</summary>
    public static void Apply(EAppLanguage language) =>
        LocalizationManager.Apply(language, Application.Current is { } application ? (key, text) => application.Resources[key] = text : null);
}
