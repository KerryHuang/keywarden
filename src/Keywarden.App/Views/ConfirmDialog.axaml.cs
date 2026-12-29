using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Keywarden.App.Views;

public sealed partial class ConfirmDialog : DialogWindow
{
    public ConfirmDialog() => InitializeComponent();

    /// <summary>預設焦點在「取消」，避免按 Enter 誤觸。</summary>
    public static async Task<bool> AskAsync(Window owner, VaultController vault, string message, string ok)
    {
        var dialog = new ConfirmDialog();
        dialog.Track(vault);
        (dialog.MessageText.Text, dialog.OkButton.Content) = (message, ok);
        dialog.Opened += (_, _) => dialog.CancelButton.Focus();
        return await dialog.ShowDialog<bool>(owner);
    }

    void OnOk(object? sender, RoutedEventArgs e) => Close(true);
    void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
