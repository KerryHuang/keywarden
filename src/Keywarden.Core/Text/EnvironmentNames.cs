using Keywarden.Core.Vault;

namespace Keywarden.Core;

/// <summary>預設環境在中文介面的顯示名稱。只用於顯示，保管檔、命令與授權一律用原名。</summary>
public static class EnvironmentNames
{
    /// <param name="all">目前所有環境的名稱；使用者自訂的名稱和中文顯示相同時改用原名，兩者才分得出來。</param>
    public static string Display(string name, IEnumerable<string> all) =>
        !Lang.IsEnglish && Chinese(name) is { } chinese && !all.Any(n => EntryKey.Normalize(n) == chinese) ? chinese : name;

    /// <summary>同時顯示中文與原名，用在要和命令對照的地方。</summary>
    public static string Full(string name, IEnumerable<string> all) =>
        Display(name, all) is var shown && shown != name ? $"{shown}（{name}）" : name;

    static string? Chinese(string name) => name switch { "PRD" => "正式", "Staging" => "測試", "Dev" => "開發", _ => null };
}
