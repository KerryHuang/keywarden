using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Keywarden.App;

/// <summary>電腦鎖定、睡眠時呼叫 <paramref name="onLock"/>；可能在背景執行緒呼叫。</summary>
public sealed partial class ScreenLockWatcher : IDisposable
{
    static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(5), SleepGap = TimeSpan.FromSeconds(30);
    readonly Action _onLock;
    readonly Timer? _poll;
    DateTime _last = DateTime.UtcNow;

    public ScreenLockWatcher(Action onLock)
    {
        _onLock = onLock;
        if (OperatingSystem.IsWindows())
        {
            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }
        else if (OperatingSystem.IsMacOS())
        {
            MacIsLocked(); // 平台呼叫有問題時在啟動就看得到，不要等到背景計時器
            _poll = new(_ => { if (OperatingSystem.IsMacOS()) Poll(); }, null, PollEvery, PollEvery);
        }
    }

    /// <summary>計時器間隔異常長，表示中間睡眠過。</summary>
    internal static bool ShouldLock(TimeSpan sinceLastCheck, bool screenLocked) => screenLocked || sinceLastCheck > SleepGap;

    [SupportedOSPlatform("windows")]
    void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect) _onLock();
    }

    [SupportedOSPlatform("windows")]
    void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) _onLock();
    }

    [SupportedOSPlatform("macos")]
    void Poll()
    {
        var now = DateTime.UtcNow;
        var gap = now - _last;
        _last = now;
        if (ShouldLock(gap, MacIsLocked())) _onLock();
    }

    [SupportedOSPlatform("macos")]
    static bool MacIsLocked()
    {
        var session = CGSessionCopyCurrentDictionary();
        if (session == 0) return false;
        var key = CFStringCreateWithCString(0, "CGSSessionScreenIsLocked", 0x08000100);
        try { return CFDictionaryGetValue(session, key) is not 0 and var value && CFBooleanGetValue(value) != 0; }
        finally { CFRelease(key); CFRelease(session); }
    }

    public void Dispose()
    {
        _poll?.Dispose();
        if (!OperatingSystem.IsWindows()) return;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
    }

    const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    [LibraryImport(CoreGraphics)] private static partial nint CGSessionCopyCurrentDictionary();
    [LibraryImport(CoreFoundation, StringMarshalling = StringMarshalling.Utf8)] private static partial nint CFStringCreateWithCString(nint allocator, string text, uint encoding);
    [LibraryImport(CoreFoundation)] private static partial nint CFDictionaryGetValue(nint dictionary, nint key);
    [LibraryImport(CoreFoundation)] private static partial byte CFBooleanGetValue(nint value);
    [LibraryImport(CoreFoundation)] private static partial void CFRelease(nint value);
}
