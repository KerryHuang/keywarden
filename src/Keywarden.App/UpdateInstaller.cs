using System.ComponentModel;
using System.Diagnostics;

namespace Keywarden.App;

/// <summary>把下載好的安裝檔交給獨立程序，它會等這個程式結束再安裝並重開。Start 回傳 false 代表沒有開始。</summary>
public sealed record UpdateInstaller(string Suffix, Func<string, bool> Start)
{
    static readonly TimeSpan ToolLimit = TimeSpan.FromMinutes(2);

    /// <summary>不是從安裝位置執行（例如從原始碼）就回傳 null，不更新。</summary>
    public static UpdateInstaller? ForCurrentInstall(string baseDirectory)
    {
        var directory = Path.TrimEndingDirectorySeparator(baseDirectory);
        if (OperatingSystem.IsWindows())
            return File.Exists(Path.Combine(directory, "unins000.exe")) ? new("-win-x64-setup.exe", StartWindows) : null;
        return OperatingSystem.IsMacOS() && AppBundle(directory) is { } app && CanWrite(Path.GetDirectoryName(app)!)
            ? new("-macos-arm64.dmg", file => StartMac(file, app)) : null;
    }

    /// <summary>由執行檔所在目錄找出 .app；不在 .app 裡為 null。</summary>
    public static string? AppBundle(string directory)
    {
        const string inside = "/Contents/MacOS";
        return directory.EndsWith(".app" + inside, StringComparison.Ordinal) ? directory[..^inside.Length] : null;
    }

    /// <summary>刪除更新時換下來的舊檔；還在執行的 kw 刪不掉，留到下次。安裝沒完成又還原不完整的（有 unfinished）可能是唯一的一份，不刪。</summary>
    public static void RemoveOld(string directory)
    {
        foreach (var old in Directory.EnumerateDirectories(directory, "old-??????????????").Where(d => Path.GetFileName(d)[4..].All(char.IsAsciiDigit) && !File.Exists(Path.Combine(d, "unfinished"))))
            Try(() => { Directory.Delete(old, true); return true; });
    }

    // 參數與 installer\keywarden.iss 一致；新版的安裝程式由舊版啟動，不能改名
    static bool StartWindows(string setup) => Try(() =>
    {
        using var p = Process.Start(new ProcessStartInfo(setup, ["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/RELAUNCH=1"]) { UseShellExecute = false });
        return p is not null;
    });

    static bool StartMac(string dmg, string app) => Try(() =>
    {
        var work = Path.GetDirectoryName(dmg)!;
        var mount = Path.Combine(work, $"mount-{Guid.NewGuid():N}"); // 上次沒卸載成功也不會撞到
        var copy = Path.Combine(Path.GetDirectoryName(app)!, ".Keywarden.app.new");
        if (Directory.Exists(copy)) Directory.Delete(copy, true);
        if (!Run("/usr/bin/hdiutil", "attach", dmg, "-nobrowse", "-readonly", "-mountpoint", mount)) return false;
        bool copied;
        try { copied = Run("/usr/bin/ditto", Path.Combine(mount, "Keywarden.app"), copy); }
        finally { Run("/usr/bin/hdiutil", "detach", mount, "-force"); }
        if (!copied || !Run("/usr/bin/codesign", "--verify", "--deep", "--strict", copy))
        {
            if (Directory.Exists(copy)) Directory.Delete(copy, true);
            return false;
        }

        var script = Path.Combine(work, "replace-app.sh");
        using (var source = typeof(UpdateInstaller).Assembly.GetManifestResourceStream("replace-app.sh")!)
        using (var target = File.Create(script)) source.CopyTo(target);
        // set -m 讓腳本自成程序群組：開機啟動時由 launchd 執行，本程式結束後同群組的程序都會被收掉
        return Run("/bin/bash", "-c", "set -m; /bin/bash \"$@\" > /dev/null 2>&1 < /dev/null &", "_", script, $"{Environment.ProcessId}", copy, app);
    });

    static bool Run(string tool, params string[] args)
    {
        using var p = Process.Start(new ProcessStartInfo(tool, args) { UseShellExecute = false })!;
        if (p.WaitForExit(ToolLimit)) return p.ExitCode == 0;
        p.Kill(true);
        return false;
    }

    static bool CanWrite(string directory) => Try(() =>
    {
        using (File.Create(Path.Combine(directory, $".keywarden-{Guid.NewGuid():N}"), 1, FileOptions.DeleteOnClose)) { }
        return true;
    });

    static bool Try(Func<bool> action)
    {
        try { return action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException) { return false; }
    }
}
