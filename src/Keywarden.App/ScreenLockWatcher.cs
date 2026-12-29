using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Keywarden.App;

/// <summary>電腦鎖定、睡眠時呼叫 <paramref name="onLock"/>；可能在背景執行緒呼叫。</summary>
public sealed partial class ScreenLockWatcher : IDisposable
{
    static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(1), SleepTolerance = TimeSpan.FromSeconds(2);
    readonly Action _onLock;
    readonly Timer? _poll;
    TimeSpan _lastTotal, _lastAwake;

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
            (_lastTotal, _lastAwake) = MacClocks();
            MacIsLocked(); // 平台呼叫有問題時在啟動就看得到，不要等到背景計時器
            _poll = new(_ => { if (OperatingSystem.IsMacOS()) Poll(); }, null, PollEvery, PollEvery);
        }
    }

    /// <summary>經過時間比清醒時間多，表示中間睡眠過。</summary>
    internal static bool ShouldLock(TimeSpan total, TimeSpan awake, bool screenLocked) => screenLocked || total - awake > SleepTolerance;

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
        var (total, awake) = MacClocks();
        var (sinceTotal, sinceAwake) = (total - _lastTotal, awake - _lastAwake);
        (_lastTotal, _lastAwake) = (total, awake);
        if (ShouldLock(sinceTotal, sinceAwake, MacIsLocked())) _onLock();
    }

    /// <summary>兩個時鐘都不受調整系統時間影響：CLOCK_MONOTONIC_RAW（4）含睡眠，CLOCK_UPTIME_RAW（8）不含。</summary>
    [SupportedOSPlatform("macos")]
    static (TimeSpan Total, TimeSpan Awake) MacClocks() =>
        (TimeSpan.FromTicks((long)(clock_gettime_nsec_np(4) / 100)), TimeSpan.FromTicks((long)(clock_gettime_nsec_np(8) / 100)));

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
    [LibraryImport("/usr/lib/libSystem.dylib")] private static partial ulong clock_gettime_nsec_np(int clock);
    [LibraryImport(CoreGraphics)] private static partial nint CGSessionCopyCurrentDictionary();
    [LibraryImport(CoreFoundation, StringMarshalling = StringMarshalling.Utf8)] private static partial nint CFStringCreateWithCString(nint allocator, string text, uint encoding);
    [LibraryImport(CoreFoundation)] private static partial nint CFDictionaryGetValue(nint dictionary, nint key);
    [LibraryImport(CoreFoundation)] private static partial byte CFBooleanGetValue(nint value);
    [LibraryImport(CoreFoundation)] private static partial void CFRelease(nint value);
}
