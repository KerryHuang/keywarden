using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Path = Avalonia.Controls.Shapes.Path;

namespace Keywarden.App;

/// <summary>按下後看不出變化的按鈕：在按鈕上短暫顯示結果。同時只有最後一個顯示。在 UI 執行緒呼叫。</summary>
static class Feedback
{
    static readonly TimeSpan KeepFor = TimeSpan.FromSeconds(2);
    static Action? _restore;

    /// <summary>旁邊顯示文字；圖示按鈕同時換成打勾。</summary>
    public static void Show(Control control, string text)
    {
        Clear();
        var (tip, placement) = (ToolTip.GetTip(control), ToolTip.GetPlacement(control));
        var icon = (control as Button)?.Content as Path;
        var data = icon?.Data;
        var timer = DispatcherTimer.RunOnce(Clear, KeepFor);
        void OnRowChanged(object? sender, EventArgs e) => Clear(); // 清單捲動時，同一顆按鈕會換給別筆用
        _restore = () =>
        {
            timer.Dispose();
            control.DataContextChanged -= OnRowChanged;
            control.Classes.Remove("done");
            if (icon is not null) icon.Data = data;
            ToolTip.SetIsOpen(control, false);
            ToolTip.SetTip(control, tip);
            ToolTip.SetPlacement(control, placement);
        };
        control.DataContextChanged += OnRowChanged;
        control.Classes.Add("done");
        if (icon is not null && Application.Current!.TryGetResource("IconCheck", null, out var check)) icon.Data = (Geometry)check!;
        ToolTip.SetTip(control, text);
        ToolTip.SetPlacement(control, PlacementMode.Top);
        ToolTip.SetIsOpen(control, true);
    }

    public static void Clear()
    {
        var restore = _restore;
        _restore = null;
        restore?.Invoke();
    }
}
