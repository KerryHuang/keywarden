using Avalonia.Automation;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keywarden.App;
using Keywarden.App.Views;
using Keywarden.Core.Vault;
using Keywarden.Tests;

[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]

namespace Keywarden.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App.App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

static class Ui
{
    public static void Click(Button button)
    {
        Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled, $"按鈕不能按：{button.Name ?? button.Content}");
        button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    public static async Task Until(Func<bool> condition, [CallerArgumentExpression(nameof(condition))] string? what = null)
    {
        for (var i = 0; i < 500; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition()) return;
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Assert.Fail($"等不到：{what}");
    }

    public static T Dialog<T>(Window owner) where T : Window
    {
        Dispatcher.UIThread.RunJobs();
        return Assert.IsType<T>(Assert.Single(owner.OwnedWindows));
    }

    public static Button Button(Visual root, string content) =>
        root.GetVisualDescendants().OfType<Button>().First(b => (b.Content as string == content || ToolTip.GetTip(b) as string == content) && b.IsEffectivelyVisible);

    /// <summary>找文字相同的第一個按鈕；<see cref="Button"/> 找的是圖示的提示。</summary>
    public static Button ByText(Visual root, string text)
    {
        Dispatcher.UIThread.RunJobs();
        return root.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == text && b.IsEffectivelyVisible);
    }

    public static List<NavItem> Items(ItemsControl nav) => [.. nav.Items.Cast<NavItem>()];
    public static Button Nav(ItemsControl nav, string text)
    {
        Dispatcher.UIThread.RunJobs();
        return nav.GetVisualDescendants().OfType<Button>().Single(b => ((NavItem)b.DataContext!).Text == text);
    }
}

sealed class FakeStartupStore : IStartupStore
{
    public string? Content;
    public string? Read() => Content;
    public void Write(string content) => Content = content;
    public void Delete() => Content = null;
}

sealed class FakeFilePicker : IFilePicker
{
    public string? SavePath, OpenPath, FolderPath, BackupPath;
    public int SaveCalls;
    public Task<string?> SaveAsync(TopLevel owner, string suggestedName) { SaveCalls++; return Task.FromResult(SavePath); }
    public Task<string?> OpenAsync(TopLevel owner) => Task.FromResult(OpenPath);
    public Task<string?> FolderAsync(TopLevel owner) => Task.FromResult(FolderPath);
    public Task<string?> OpenBackupAsync(TopLevel owner) => Task.FromResult(BackupPath);
}

sealed class MemoryClipboard : IClipboardAccess
{
    public string? Text;
    public bool Secret, Busy;
    public Task SetAsync(string text, bool secret) { if (Busy) throw new InvalidOperationException(); (Text, Secret) = (text, secret); return Task.CompletedTask; }
    public Task<string?> GetTextAsync() => Task.FromResult(Text);
    public Task ClearAsync() { Text = null; return Task.CompletedTask; }
}

/// <summary>開好主視窗的完整程式，資料在暫存目錄。</summary>
sealed class AppFixture : IDisposable
{
    public readonly VaultFixture F = new();
    public readonly MemoryClipboard Clipboard = new();
    public readonly FakeFilePicker Files = new();
    public readonly FakeStartupStore Startup = new();
    public readonly FakeApprover Approver = new();
    public readonly Keywarden.App.Broker.BrokerService Broker;
    public Services Services;
    public MainWindow Window = null!;
    public VaultController Vault => F.Vault;

    public readonly FakeGitHub Hub = new();
    public readonly UpdateService Updates;
    public readonly List<string> Installed = [];
    public bool InstallerStarts = true;
    public int Exits;

    UpdateInstaller Installer => new(FakeGitHub.Suffix, path => { Installed.Add(path); return InstallerStarts; });

    public AppFixture()
    {
        Broker = new(F.Vault, Approver, F.Time);
        Updates = new(new(new(Hub, false), F.Dir["home/updates"], new(0, 2, 0), FakeGitHub.Suffix), Installer, Broker, new(0, 2, 0), F.Time);
        Updates.ExitRequested += () => Exits++;
        Services = new(F.Vault, Broker, new(Clipboard, F.Time), new(Startup, "keywarden.exe", false), Files, F.Time, new(8192, 1), NewBackups(), Updates);
    }

    BackupScheduler NewBackups() => new(F.Vault, new BackupCopies("PC1").Write, F.Dir["home"], F.Time);

    /// <summary>讀取改過的備份位置，等同重新啟動程式。</summary>
    public void RestartBackups() { Services.Backups.Dispose(); Services = Services with { Backups = NewBackups() }; }

    public void Show()
    {
        Window = new(Services);
        Window.Show();
        Dispatcher.UIThread.RunJobs();
    }

    public async Task<VaultView> ShowUnlocked(params CredentialEntry[] entries)
    {
        F.CreateFile(entries);
        await Vault.UnlockAsync(VaultFixture.Password);
        Show();
        return View<VaultView>();
    }

    public T View<T>() where T : Control { Dispatcher.UIThread.RunJobs(); return Assert.IsType<T>(Window.Content); }

    public void Dispose()
    {
        Window?.CloseForExit();
        Services.Backups.Dispose();
        Updates.Dispose();
        for (var i = 0; Updates.Checking && i < 500; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); } // 下載停下來才能刪暫存目錄
        F.Dispose();
    }
}
