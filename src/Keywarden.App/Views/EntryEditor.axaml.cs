using Avalonia.Interactivity;
using Keywarden.Core.Vault;

namespace Keywarden.App.Views;

public sealed partial class EntryEditor : DialogWindow
{
    readonly Services _services;
    readonly string _id;

    /// <param name="environment">新增時預先選好的環境。</param>
    public EntryEditor(Services services, CredentialEntry? entry, string? environment)
    {
        (_services, _id) = (services, entry?.Id ?? "");
        InitializeComponent();
        Track(services.Vault);
        Title = entry is null ? "新增帳密" : "編輯帳密";
        var data = services.Vault.Data!;
        NameInput.ItemsSource = data.Entries.Select(e => e.Name).Distinct().Order().ToList();
        EnvironmentInput.ItemsSource = data.Environments.Select(e => e.Name).ToList();
        EnvironmentInput.SelectedItem = entry?.Environment ?? data.Environments.FirstOrDefault(e => e.Name == environment)?.Name;
        if (entry is not null)
            (NameInput.Text, HostInput.Text, AccountInput.Text, PasswordInput.Text, DescriptionInput.Text) = (entry.Name, entry.Host, entry.Account, entry.Password, entry.Description);
        Opened += (_, _) => NameInput.Focus();
    }

    void OnRevealChanged(object? sender, RoutedEventArgs e) => PasswordInput.PasswordChar = RevealToggle.IsChecked == true ? '\0' : '●';

    void OnSave(object? sender, RoutedEventArgs e)
    {
        if (_services.Vault.Data is not { } data) return;
        try
        {
            _services.Vault.Save(data.Upsert(new(_id, NameInput.Text ?? "", EnvironmentInput.SelectedItem as string ?? "", HostInput.Text ?? "",
                AccountInput.Text ?? "", PasswordInput.Text ?? "", DescriptionInput.Text ?? "", _services.Time.GetUtcNow())));
            Close(true);
        }
        catch (Exception ex) when (UserError.TryDescribe(ex, out var text)) { (ErrorText.Text, ErrorText.IsVisible) = (text, true); }
    }

    void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
