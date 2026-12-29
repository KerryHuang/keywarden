using System.ComponentModel;
using Avalonia.Media;
using Keywarden.Core.Vault;

namespace Keywarden.App.Views;

public sealed class EntryRow(CredentialEntry entry, string color) : INotifyPropertyChanged
{
    bool _revealed;
    public event PropertyChangedEventHandler? PropertyChanged;

    public CredentialEntry Entry => entry;
    public IBrush EnvironmentBrush { get; } = Color.TryParse(color, out var c) ? new SolidColorBrush(c) : Brushes.Gray;
    public bool HasHost => entry.Host.Length > 0;
    public bool HasAccount => entry.Account.Length > 0;
    public bool HasPassword => entry.Password.Length > 0;
    public string Summary => entry.Description.ReplaceLineEndings(" ");
    /// <summary>遮住時固定長度，不洩漏密碼有多長。</summary>
    public string PasswordText => !HasPassword ? "（無）" : _revealed ? entry.Password : "••••••••";

    public bool Revealed
    {
        get => _revealed;
        set { _revealed = value; PropertyChanged?.Invoke(this, new(nameof(PasswordText))); }
    }
}
