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
        root.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == content && b.IsEffectivelyVisible);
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
    public string? SavePath, OpenPath;
    public int SaveCalls;
    public Task<string?> SaveAsync(TopLevel owner, string suggestedName) { SaveCalls++; return Task.FromResult(SavePath); }
    public Task<string?> OpenAsync(TopLevel owner) => Task.FromResult(OpenPath);
}

sealed class MemoryClipboard : IClipboardAccess
{
    public string? Text;
    public bool Secret;
    public Task SetAsync(string text, bool secret) { (Text, Secret) = (text, secret); return Task.CompletedTask; }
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
    public readonly Services Services;
    public MainWindow Window = null!;
    public VaultController Vault => F.Vault;

    public AppFixture()
    {
        Broker = new(F.Vault, Approver, F.Time);
        Services = new(F.Vault, Broker, new(Clipboard, F.Time), new(Startup, "keywarden.exe", false), Files, F.Time, new(8192, 1));
    }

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
        F.Dispose();
    }
}
