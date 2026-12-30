using System.Globalization;

namespace Keywarden.Core.Vault;

/// <summary>以時間命名的備份檔。</summary>
static class BackupName
{
    const string Prefix = "vault-", Extension = ".kwv", Stamp = "yyyyMMddHHmmssfff";

    public static string For(DateTimeOffset at) => Prefix + at.UtcDateTime.ToString(Stamp, CultureInfo.InvariantCulture) + Extension;

    /// <summary>資料夾裡由 keywarden 命名的備份，新到舊；其他檔案一律忽略。</summary>
    public static IReadOnlyList<BackupInfo> List(string folder) => !Directory.Exists(folder) ? [] :
        [.. from path in Directory.EnumerateFiles(folder, Prefix + "*" + Extension)
            let created = Parse(path)
            where created is not null
            orderby created descending
            select new BackupInfo(path, created.Value)];

    static DateTimeOffset? Parse(string path) =>
        DateTimeOffset.TryParseExact(Path.GetFileNameWithoutExtension(path)[Prefix.Length..], Stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;
}

/// <summary>把加密的保管檔另存到使用者選的資料夾，例如會同步到雲端的資料夾。</summary>
/// <param name="machine">電腦名稱；多台電腦共用同一個位置時各用各的子資料夾。</param>
public sealed class BackupCopies(string machine)
{
    const int Keep = 5;
    readonly string _name = "keywarden-" + Clean(machine);

    /// <param name="readAt">讀取 <paramref name="vault"/> 的時間，用來判斷它屬於變更主密碼之前或之後。</param>
    /// <param name="passwordChangedAt">早於這個時間的備份仍可用舊密碼開啟，寫入成功後刪除。</param>
    public void Write(string folder, byte[] vault, DateTimeOffset readAt, DateTimeOffset? passwordChangedAt)
    {
        // 不自行建立：磁碟沒掛載時會變成寫進本機的同名資料夾
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(T("找不到資料夾 {0}", folder));
        var target = Directory.CreateDirectory(Path.Combine(folder, _name)).FullName;
        var latest = BackupName.List(target).FirstOrDefault();
        if (latest is null || !File.ReadAllBytes(latest.Path).AsSpan().SequenceEqual(vault))
        {
            // 時鐘倒退時接在最新一份之後，清理才不會刪到剛寫好的
            var at = latest is not null && readAt <= latest.CreatedAt ? latest.CreatedAt.AddMilliseconds(1) : readAt;
            AtomicFile.Write(Path.Combine(target, BackupName.For(at)), vault);
        }
        // 最新一份就是目前的內容，不論時間都要留著
        var older = BackupName.List(target).Skip(1).ToList();
        foreach (var backup in older.Where((b, i) => i >= Keep - 1 || b.CreatedAt < passwordChangedAt)) File.Delete(backup.Path);
    }

    /// <summary>換掉任一平台不能用在檔名的字元；雲端資料夾可能同步到另一個平台。</summary>
    static string Clean(string name)
    {
        var text = string.Concat(name.Select(c => c < ' ' || "<>:\"/\\|?*".Contains(c) ? '-' : c)).TrimEnd('.', ' ');
        return text.Length > 0 ? text : "computer";
    }
}
