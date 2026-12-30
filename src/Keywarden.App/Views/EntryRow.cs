using System.ComponentModel;
using Avalonia.Media;
using Keywarden.Core.Vault;

namespace Keywarden.App.Views;

public sealed class EntryRow(CredentialEntry entry, string environment, string color) : INotifyPropertyChanged
{
    bool _revealed;
    public event PropertyChangedEventHandler? PropertyChanged;

    public CredentialEntry Entry => entry;
    /// <summary>環境的顯示名稱。</summary>
    public string EnvironmentText => environment;
    public IBrush EnvironmentBrush { get; } = Brush(color);
    internal static IBrush Brush(string color) => Color.TryParse(color, out var c) ? new SolidColorBrush(c) : Brushes.Gray;
    public bool HasCategory => entry.Category.Length > 0;
    /// <summary>名稱可能被截斷，視窗窄時說明欄也會隱藏。</summary>
    public string NameTip => string.Join("\n", new[] { entry.Name, entry.Category, entry.Description }.Where(t => t.Length > 0));
    // 給螢幕閱讀器：每一列的圖示都一樣，名稱要說得出是哪一筆
    public string CopyHostLabel => Label(T("複製主機"));
    public string CopyAccountLabel => Label(T("複製帳號"));
    public string CopyPasswordLabel => Label(T("複製密碼"));
    public string RevealLabel => Label(T("按住顯示密碼"));
    public string EditLabel => Label(T("編輯"));
    public string DeleteLabel => Label(T("刪除"));
    internal string Label(string action) => $"{action} {string.Join(" / ", new[] { entry.Name, environment, HasHost ? $"{T("主機")} {entry.Host}" : "", HasAccount ? $"{T("帳號")} {entry.Account}" : "" }.Where(t => t.Length > 0))}";
    public bool HasHost => entry.Host.Length > 0;
    public bool HasAccount => entry.Account.Length > 0;
    public bool HasPassword => entry.Password.Length > 0;
    public string Summary => entry.Description.ReplaceLineEndings(" ");
    /// <summary>遮住時固定長度，不洩漏密碼有多長。</summary>
    public string PasswordText => !HasPassword ? T("（無）") : _revealed ? entry.Password : "••••••••";

    public bool Revealed
    {
        get => _revealed;
        set { _revealed = value; PropertyChanged?.Invoke(this, new(nameof(PasswordText))); }
    }
}
