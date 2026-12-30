using Avalonia.Controls;
using Keywarden.Core.Update;

namespace Keywarden.App;

/// <summary>系統匣圖示的選單。</summary>
sealed class TrayMenu
{
    readonly NativeMenuItem _update = new() { IsVisible = false }, _open = new(), _lock = new(), _exit = new();
    Ready? _ready;

    public TrayMenu(Action open, Action @lock, Action exit, Action install)
    {
        _update.Click += (_, _) => install();
        _open.Click += (_, _) => open();
        _lock.Click += (_, _) => @lock();
        _exit.Click += (_, _) => exit();
        Menu = new() { Items = { _update, _open, _lock, new NativeMenuItemSeparator(), _exit } };
        Refresh();
    }

    public NativeMenu Menu { get; }

    /// <summary>備妥的新版；沒有時不顯示那一項。</summary>
    public void Update(Ready? ready)
    {
        _ready = ready;
        Refresh();
    }

    /// <summary>語言改變後更新文字。</summary>
    public void Refresh()
    {
        (_open.Header, _lock.Header, _exit.Header) = (T("開啟"), T("上鎖"), T("結束"));
        _update.IsVisible = _ready is not null;
        _update.Header = T("更新到 {0} 並重新啟動", _ready?.Version.ToString(3));
    }
}
