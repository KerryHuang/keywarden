using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Keywarden.App;

/// <summary>macOS 的螢幕休眠時建不起畫面更新的計時器，Avalonia 會直接讓程式當掉；只影響啟動，執行中休眠沒有問題。</summary>
static partial class MacDisplay
{
    /// <summary>等到螢幕可用才返回，例如登入時自動啟動或更新後重開，剛好遇到螢幕關著。</summary>
    [SupportedOSPlatform("macos")]
    public static void WaitUntilAwake() { while (!IsAwake()) Thread.Sleep(1000); }

    /// <summary>建立和 Avalonia 相同的計時器來判斷，成功就馬上釋放。</summary>
    [SupportedOSPlatform("macos")]
    internal static bool IsAwake()
    {
        if (CVDisplayLinkCreateWithActiveCGDisplays(out var link) != 0) return false;
        CVDisplayLinkRelease(link);
        return true;
    }

    const string CoreVideo = "/System/Library/Frameworks/CoreVideo.framework/CoreVideo";
    [LibraryImport(CoreVideo)] private static partial int CVDisplayLinkCreateWithActiveCGDisplays(out nint link);
    [LibraryImport(CoreVideo)] private static partial void CVDisplayLinkRelease(nint link);
}
