using System.Globalization;
using Avalonia;
using Avalonia.Styling;
using Keywarden.Core;

namespace Keywarden.App;

/// <summary>把外觀與語言設定套用到整個程式。</summary>
static class Appearance
{
    public static void Apply(Core.Theme theme) => Application.Current!.RequestedThemeVariant = theme switch
    {
        Core.Theme.Light => ThemeVariant.Light,
        Core.Theme.Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };

    /// <returns>語言是否改變；已建立的畫面要重建才會換。</returns>
    public static bool Apply(Settings settings)
    {
        Apply(settings.Theme);
        var before = Lang.IsEnglish;
        Lang.Use(settings.Language, CultureInfo.CurrentUICulture);
        return before != Lang.IsEnglish;
    }
}
