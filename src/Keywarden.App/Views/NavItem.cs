using System.ComponentModel;
using Avalonia.Media;

namespace Keywarden.App.Views;

/// <summary>左側的一個類別或環境。</summary>
/// <param name="Value">篩選用的原名；空字串表示未分類。</param>
/// <param name="Text">顯示名稱。</param>
/// <param name="Count">全部帳密中的筆數，不隨搜尋改變。</param>
public sealed record NavItem(string Value, string Text, int Count, IBrush? Dot = null) : INotifyPropertyChanged
{
    bool _selected;
    public event PropertyChangedEventHandler? PropertyChanged;

    public bool HasDot => Dot is not null;
    /// <summary>給螢幕閱讀器。</summary>
    public string Label => $"{Text} {Count}";

    public bool IsSelected
    {
        get => _selected;
        set { _selected = value; PropertyChanged?.Invoke(this, new(nameof(IsSelected))); }
    }
}
