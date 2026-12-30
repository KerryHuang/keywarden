using System.ComponentModel;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Keywarden.Core;
using Keywarden.Core.Transfer;

namespace Keywarden.App.Views;

public sealed class ConflictRow(ImportConflict conflict, string environment) : INotifyPropertyChanged
{
    int _choice;
    public event PropertyChangedEventHandler? PropertyChanged;
    public int Line => conflict.Incoming.Line;
    public string Label => string.Join(" / ", conflict.Existing.Name, environment, conflict.Existing.Host, conflict.Existing.Account);
    public ConflictChoice Choice => (ConflictChoice)_choice;

    /// <summary>順序與 <see cref="ConflictChoice"/> 相同；清單重建時 ComboBox 會送來 -1，忽略它。</summary>
    public int ChoiceIndex
    {
        get => _choice;
        set { if (value < 0) return; _choice = value; PropertyChanged?.Invoke(this, new(nameof(ChoiceIndex))); }
    }
}

public sealed partial class ImportDialog : DialogWindow
{
    readonly Services _services;
    readonly string _path;
    readonly byte[] _file = [];
    readonly bool _encrypted;
    ImportPlan? _plan;
    List<ConflictRow> _conflicts = [];

    public ImportDialog(Services services, string path)
    {
        (_services, _path) = (services, path);
        InitializeComponent();
        Track(services.Vault);
        FileText.Text = path;
        Closed += (_, _) => Discard();
        FilePasswordPanel.IsVisible = false;
        try
        {
            _file = File.ReadAllBytes(path);
            _encrypted = _file.AsSpan().StartsWith("KWX1"u8);
            if (_encrypted) FilePasswordPanel.IsVisible = true;
            else Preview(CsvTransfer.Read(_file));
        }
        catch (Exception ex) when (UserError.TryDescribe(ex, out var text)) { ShowError(text); }
    }

    internal bool HoldsContent => _plan is not null || _conflicts.Count > 0 || _file.AsSpan().ContainsAnyExcept((byte)0);

    void Discard()
    {
        CryptographicOperations.ZeroMemory(_file);
        ConflictList.ItemsSource = null;
        (_plan, _conflicts) = (null, []);
    }

    void ShowError(string? text) => (ErrorText.Text, ErrorText.IsVisible) = (text, text is not null);

    async void OnOpenFile(object? sender, RoutedEventArgs e)
    {
        var password = FilePasswordInput.Text ?? "";
        ShowError(null);
        IsEnabled = false;
        try
        {
            var source = await Task.Run(() => EncryptedExport.Read(_file, password));
            if (IsClosed || _services.Vault.Data is null) return;
            FilePasswordPanel.IsVisible = false;
            Preview(source);
        }
        catch (Exception ex) when (UserError.TryDescribe(ex, out var text)) { ShowError(text); }
        finally { IsEnabled = true; }
    }

    void Preview(ImportSource source)
    {
        var data = _services.Vault.Data!;
        _plan = ImportPlan.Build(data, source);
        string[] names = [.. data.EnvironmentNames, .. _plan.NewEnvironments.Select(e => e.Name)];
        _conflicts = [.. _plan.Conflicts.Select(c => new ConflictRow(c, EnvironmentNames.Full(c.Existing.Environment, names)))];
        SummaryText.Text = T("新增 {0} 筆、重複 {1} 筆、錯誤 {2} 筆", _plan.New.Length, _plan.Conflicts.Length, _plan.Errors.Length);
        EnvironmentText.Text = T("會新增環境：{0}（預設每次都要核准）", string.Join(T("、"), _plan.NewEnvironments.Select(e => EnvironmentNames.Full(e.Name, names))));
        EnvironmentText.IsVisible = _plan.NewEnvironments.Length > 0;
        ErrorList.Text = string.Join("\n", _plan.Errors);
        ErrorList.IsVisible = _plan.Errors.Length > 0;
        ConflictHint.IsVisible = ConflictList.IsVisible = _conflicts.Count > 0;
        ConflictList.ItemsSource = _conflicts;
        PreviewPanel.IsVisible = true;
        ImportButton.IsEnabled = _plan.New.Length + _plan.Conflicts.Length > 0;
    }

    void OnApplyToAll(object? sender, RoutedEventArgs e)
    {
        var choice = ((ConflictRow)((Control)sender!).DataContext!).ChoiceIndex;
        foreach (var row in _conflicts) row.ChoiceIndex = choice;
    }

    void OnImport(object? sender, RoutedEventArgs e)
    {
        if (_plan is not { } plan || _services.Vault.Data is not { } data) return;
        try
        {
            _services.Vault.Save(plan.Apply(data, _conflicts.ToDictionary(c => c.Line, c => c.Choice)));
            var overwritten = _conflicts.Count(c => c.Choice == ConflictChoice.Overwrite);
            var message = T("已新增 {0} 筆、覆蓋 {1} 筆", plan.New.Length, overwritten);
            Close(_encrypted ? message : T("{0}。{1} 是明文，請記得刪除", message, Path.GetFileName(_path)));
        }
        catch (Exception ex) when (UserError.TryDescribe(ex, out var text)) { ShowError(text); }
    }

    void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
