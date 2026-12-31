using System.Security.Cryptography;
using System.Text;

namespace Keywarden.Core;

/// <summary>資料目錄；設了 KEYWARDEN_HOME 就用它，供測試與實機驗收隔離真實資料。</summary>
public sealed record AppPaths(string Directory)
{
    static string DefaultDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "keywarden");

    public static AppPaths Default =>
        new(Environment.GetEnvironmentVariable("KEYWARDEN_HOME") is { Length: > 0 } home ? Path.GetFullPath(home) : DefaultDirectory);

    public string Settings => Path.Combine(Directory, "settings.json");
    /// <summary>由 Windows Hello 或 Touch ID 包住的資料金鑰。</summary>
    public string Hello => Path.Combine(Directory, "hello.json");
    public string InstanceLock => Path.Combine(Directory, "instance.lock");

    /// <summary>系統金鑰中心的項目名稱；自訂目錄各用各的，不會覆寫真實金鑰。</summary>
    public string KeyService => Directory == DefaultDirectory
        ? "keywarden"
        : "keywarden-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(Directory))))[..12];
}
