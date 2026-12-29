using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Keywarden.App.Views;

/// <summary>對話框共用行為：操作會重新計算閒置時間、Esc 關閉、關閉後清空輸入。</summary>
public class DialogWindow : Window
{
    readonly List<TextBox> _inputs = [];

    /// <summary>視窗已關閉或已上鎖；每次 await 之後都要檢查。可在背景讀取。</summary>
    protected bool IsClosed => _closed;
    volatile bool _closed;

    public DialogWindow()
    {
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        Opened += (_, _) => _inputs.AddRange(this.GetVisualDescendants().OfType<TextBox>());
        Closed += (_, _) => { _closed = true; foreach (var input in _inputs) input.Text = ""; };
        KeyDown += (_, e) => { if (e.Key == Key.Escape && !e.Handled) Close(); };
    }

    protected override Type StyleKeyOverride => typeof(Window);

    protected void Track(VaultController vault)
    {
        Activity.Track(this, vault);
        // Closed 事件可能晚於已排隊的 await 後續，所以上鎖當下就要標記
        void OnStateChanged() => _closed |= vault.State != VaultState.Unlocked;
        vault.StateChanged += OnStateChanged;
        Closed += (_, _) => vault.StateChanged -= OnStateChanged;
    }
}

static class Activity
{
    /// <summary>視窗內任何鍵盤滑鼠操作都算使用中。</summary>
    public static void Track(Window window, VaultController vault)
    {
        void Touch(object? sender, RoutedEventArgs e) => vault.Touch();
        foreach (var routed in new RoutedEvent[] { InputElement.KeyDownEvent, InputElement.TextInputEvent, InputElement.PointerPressedEvent, InputElement.PointerMovedEvent, InputElement.PointerWheelChangedEvent })
            window.AddHandler(routed, (EventHandler<RoutedEventArgs>)Touch, RoutingStrategies.Tunnel, true);
    }
}
