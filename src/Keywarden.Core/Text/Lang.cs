using System.Globalization;
using System.Resources;

namespace Keywarden.Core;

public enum Language { System, Chinese, English }

/// <summary>介面文字。程式裡直接寫中文原文，英文對照在 English.resx。</summary>
public static class Lang
{
    static readonly ResourceManager English = new("Keywarden.Core.Text.English", typeof(Lang).Assembly);

    /// <summary>整個程式共用；沒有呼叫過 <see cref="Use"/> 時是中文。</summary>
    public static bool IsEnglish { get; private set; }

    /// <param name="system">選「跟隨系統」時依它決定：中文用中文，其他用英文。</param>
    public static void Use(Language choice, CultureInfo system) => IsEnglish = choice switch
    {
        Language.Chinese => false,
        Language.English => true,
        _ => system.TwoLetterISOLanguageName != "zh",
    };

    /// <param name="chinese">中文原文，可含 {0} 這類參數；必須直接寫字串，測試才掃得到缺漏。</param>
    public static string T(string chinese, params object?[] args)
    {
        var text = IsEnglish ? English.GetString(chinese, CultureInfo.InvariantCulture) ?? chinese : chinese;
        return args.Length == 0 ? text : string.Format(CultureInfo.CurrentCulture, text, args);
    }
}
