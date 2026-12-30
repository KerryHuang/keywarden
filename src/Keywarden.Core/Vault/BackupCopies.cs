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
/// <param name="machine">電腦名稱；多台電腦共用同一個位置時各用各的子資料夾；同名時以 <see cref="SealedFile.KeyId(ReadOnlySpan{byte})"/> 區分，不清理別人的。</param>
public sealed class BackupCopies(string machine)
{
    const int Keep = 5;
    readonly string _name = "keywarden-" + Clean(machine);

    /// <param name="readAt">讀取 <paramref name="vault"/> 的時間，用在檔名。</param>
    /// <param name="retired">變更主密碼前用過的金鑰；這些備份仍可用舊密碼開啟，寫入成功後刪除。</param>
    public void Write(string folder, byte[] vault, DateTimeOffset readAt, IReadOnlyCollection<string> retired)
    {
        SealedFile.CheckKind(FileKind.Vault, vault); // 損壞的內容不能擠掉好的備份
        // 不自行建立：磁碟沒掛載時會變成寫進本機的同名資料夾
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(T("找不到資料夾"));
        var target = Directory.CreateDirectory(Path.Combine(folder, _name)).FullName;
        var current = SealedFile.KeyId(vault);
        var all = BackupName.List(target).Select(b => (b.Path, b.CreatedAt, Key: KeyId(b.Path))).ToList();
        var mine = all.Where(b => b.Key == current).Select(b => b.Path).ToList();
        var write = mine.Count == 0 || !File.ReadAllBytes(mine[0]).AsSpan().SequenceEqual(vault);
        if (write)
        {
            // 時鐘倒退時接在最新一份之後，清理才不會刪到剛寫好的
            var at = all.Count > 0 && readAt <= all[0].CreatedAt ? all[0].CreatedAt.AddMilliseconds(1) : readAt;
            AtomicFile.Write(Path.Combine(target, BackupName.For(at)), vault);
        }
        // 還原後目前用的可能就是停用過的金鑰，那時要留著；認不得的可能是同名電腦的，也不動
        var old = all.Where(b => b.Key is not null && b.Key != current && retired.Contains(b.Key)).Select(b => b.Path);
        foreach (var path in mine.Skip(write ? Keep - 1 : Keep).Concat(old)) File.Delete(path);
    }

    static string? KeyId(string path)
    {
        using var file = File.OpenRead(path);
        var head = new byte[SealedFile.KeyIdLength];
        return SealedFile.KeyId(head.AsSpan(0, file.ReadAtLeast(head, head.Length, false)));
    }

    /// <summary>換掉任一平台不能用在檔名的字元；雲端資料夾可能同步到另一個平台。</summary>
    static string Clean(string name)
    {
        var text = string.Concat(name.Select(c => c < ' ' || "<>:\"/\\|?*".Contains(c) ? '-' : c)).TrimEnd('.', ' ');
        return text.Length > 0 ? text : "computer";
    }
}
