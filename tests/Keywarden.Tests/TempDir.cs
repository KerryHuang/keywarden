namespace Keywarden.Tests;

/// <summary>測試專用暫存目錄，結束時刪除。</summary>
public sealed class TempDir : IDisposable
{
    public string Root { get; } = RealPath(Directory.CreateTempSubdirectory("keywarden-").FullName);
    // macOS 的 /var 連到 /private/var，子程序回報的工作目錄是後者
    static string RealPath(string path) => OperatingSystem.IsMacOS() && path.StartsWith("/var/", StringComparison.Ordinal) ? "/private" + path : path;
    public string this[string relative] => Path.GetFullPath(Path.Combine(Root, relative));

    public string Write(string relative, string content)
    {
        var path = this[relative];
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        for (var i = 0; ; i++)
            try { Directory.Delete(Root, true); return; }
            catch (IOException) when (i < 40) { Thread.Sleep(50); } // 剛終止的子程序可能還佔著資料夾
    }
}
