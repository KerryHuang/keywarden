using Avalonia.Markup.Xaml;
using Keywarden.Core;

namespace Keywarden.App;

/// <summary>XAML 中的介面文字，寫成 {l:T '中文原文'}。建立畫面時決定語言，切換語言要重建畫面。</summary>
public sealed class TExtension(string chinese) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider services) => Lang.T(chinese);
}
