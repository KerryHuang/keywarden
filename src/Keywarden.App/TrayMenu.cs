using Avalonia.Controls;

namespace Keywarden.App;

/// <summary>系統匣圖示的選單。</summary>
sealed class TrayMenu
{
    readonly NativeMenuItem _open = new(), _lock = new(), _exit = new();

    public TrayMenu(Action open, Action @lock, Action exit)
    {
        _open.Click += (_, _) => open();
        _lock.Click += (_, _) => @lock();
        _exit.Click += (_, _) => exit();
        Menu = new() { Items = { _open, _lock, new NativeMenuItemSeparator(), _exit } };
        Refresh();
    }

    public NativeMenu Menu { get; }

    /// <summary>語言改變後更新文字。</summary>
    public void Refresh() => (_open.Header, _lock.Header, _exit.Header) = (T("開啟"), T("上鎖"), T("結束"));
}
