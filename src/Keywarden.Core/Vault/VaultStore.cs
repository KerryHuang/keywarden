using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Keywarden.Core.Broker;

namespace Keywarden.Core.Vault;

public static class PasswordRule
{
    public const int MinLength = 12;
    public static void Check(string password)
    {
        if (password.Length < MinLength) throw new VaultRuleException(T("密碼至少 {0} 字元", MinLength));
    }
}

public sealed record BackupInfo(string Path, DateTimeOffset CreatedAt);

/// <summary>保管檔的存取。寫入一律先寫暫存檔再置換，並保留最近幾份加密備份。</summary>
public sealed class VaultStore(string directory, KdfParams kdf, TimeProvider time)
{
    const int KeepBackups = 5;
    static readonly TimeSpan KeepAudit = TimeSpan.FromDays(90);
    static readonly JsonSerializerOptions Json = new() { RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true };
    const string Stamp = "yyyyMMddHHmmssfff";

    public string FilePath => Path.Combine(directory, "vault.kwv");
    string AuditPath => Path.Combine(directory, "audit.kwa");
    /// <summary>存在時，下次開啟要清掉授權。用檔案記錄，因為還原時沒有金鑰可以改內容。</summary>
    string RestoredMark => Path.Combine(directory, "restored");
    public string BackupDirectory => Path.Combine(directory, "backups");

    public bool Exists => File.Exists(FilePath);

    public VaultSession Create(string password)
    {
        PasswordRule.Check(password);
        if (Exists) throw new InvalidOperationException(T("保管檔已存在"));
        var key = RandomNumberGenerator.GetBytes(SealedFile.KeySize);
        var slot = KeySlot.Create(password, key, kdf);
        var data = VaultData.CreateDefault();
        Write(data, key, slot);
        return new(this, data, key, slot);
    }

    public VaultSession Unlock(string password) => ToSession(SealedFile.OpenWithPassword(FileKind.Vault, ReadSealed(), password));

    public VaultSession UnlockWithKey(ReadOnlySpan<byte> dataKey) => ToSession(SealedFile.OpenWithKey(FileKind.Vault, ReadSealed(), dataKey));

    /// <summary>新到舊。</summary>
    public IReadOnlyList<BackupInfo> ListBackups() => BackupName.List(BackupDirectory);

    /// <summary>現有的檔案改名保留，不刪除。備份裡的授權可能已撤銷，還原後一律失效。</summary>
    public void RestoreBackup(BackupInfo backup) => Restore(File.ReadAllBytes(backup.Path));

    /// <summary>從備份檔的內容還原；不是保管檔時丟 <see cref="SealedFileException"/>，現有檔案不變。</summary>
    public void Restore(byte[] content)
    {
        SealedFile.CheckKind(FileKind.Vault, content);
        Directory.CreateDirectory(directory);
        var temp = FilePath + ".tmp";
        File.WriteAllBytes(temp, content);
        File.WriteAllBytes(RestoredMark, []);
        if (Exists) File.Move(FilePath, UniquePath(directory, "vault.damaged-", ".kwv"));
        File.Move(temp, FilePath);
    }

    internal KeySlot NewSlot(string password, byte[] key) => KeySlot.Create(password, key, kdf);

    internal void Write(VaultData data, byte[] key, KeySlot slot)
    {
        Directory.CreateDirectory(directory);
        var plain = data.ToJson();
        byte[] file;
        try { file = SealedFile.Seal(FileKind.Vault, plain, key, slot); }
        finally { CryptographicOperations.ZeroMemory(plain); }

        var temp = FilePath + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(file);
            stream.Flush(true);
        }
        if (Exists)
        {
            Directory.CreateDirectory(BackupDirectory);
            File.Copy(FilePath, UniquePath(BackupDirectory, "vault-", ".kwv"));
        }
        File.Move(temp, FilePath, true);
        // 到這裡已經存檔成功；舊備份刪不掉只是多留一份，下次存檔會再試，不能回報成存檔失敗
        TryDeleteBackups(KeepBackups);
    }

    /// <returns>是否全部刪除。</returns>
    internal bool TryDeleteBackups(int keep)
    {
        var all = true;
        try
        {
            foreach (var old in ListBackups().Skip(keep))
                try { File.Delete(old.Path); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { all = false; }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; } // 連列出檔案都不行
        return all;
    }

    /// <summary>舊到新。讀不出來就把檔案改名保留、從空的開始；紀錄壞掉不能擋住使用帳密。</summary>
    internal List<AuditRecord> ReadAudit(byte[] key)
    {
        if (!File.Exists(AuditPath)) return [];
        try
        {
            var plain = SealedFile.OpenWithKey(FileKind.Audit, File.ReadAllBytes(AuditPath), key).Plain;
            return JsonSerializer.Deserialize<List<AuditRecord>>(plain, Json) ?? throw new JsonException();
        }
        catch (Exception e) when (e is SealedFileException or JsonException)
        {
            File.Move(AuditPath, UniquePath(directory, "audit.damaged-", ".kwa"));
            return [];
        }
    }

    internal void WriteAudit(IEnumerable<AuditRecord> records, byte[] key, KeySlot slot)
    {
        var oldest = time.GetUtcNow() - KeepAudit;
        var plain = JsonSerializer.SerializeToUtf8Bytes(records.Where(r => r.At >= oldest).ToList(), Json);
        AtomicFile.Write(AuditPath, SealedFile.Seal(FileKind.Audit, plain, key, slot));
    }

    /// <summary>加密的保管檔原樣，供另存備份。</summary>
    public byte[] ReadSealed()
    {
        try { return File.ReadAllBytes(FilePath); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { throw new SealedFileException(T("找不到保管檔")); }
    }

    VaultSession ToSession(OpenedFile opened)
    {
        try
        {
            var data = VaultData.FromJson(opened.Plain);
            if (File.Exists(RestoredMark))
            {
                data = data with { Authorizations = [] };
                Write(data, opened.DataKey, opened.Slot);
                File.Delete(RestoredMark);
            }
            return new(this, data, opened.DataKey, opened.Slot);
        }
        finally { CryptographicOperations.ZeroMemory(opened.Plain); }
    }

    string UniquePath(string folder, string prefix, string extension)
    {
        for (var at = time.GetUtcNow(); ; at = at.AddMilliseconds(1))
        {
            var path = Path.Combine(folder, prefix + at.ToString(Stamp, CultureInfo.InvariantCulture) + extension);
            if (!File.Exists(path)) return path;
        }
    }
}

/// <summary>已解鎖的保管檔；Dispose 時清除金鑰。</summary>
public sealed class VaultSession : IDisposable
{
    readonly VaultStore _store;
    VaultData _data;
    byte[] _key;
    KeySlot _slot;
    bool _disposed;

    internal VaultSession(VaultStore store, VaultData data, byte[] key, KeySlot slot) => (_store, _data, _key, _slot) = (store, data, key, slot);

    public VaultData Data { get { Check(); return _data; } }

    /// <summary>寫入成功後才更新 Data。</summary>
    public void Save(VaultData data)
    {
        Check();
        _store.Write(data, _key, _slot);
        _data = data;
    }

    /// <summary>目前主密碼的 <see cref="SealedFile.KeyId(ReadOnlySpan{byte})"/>。</summary>
    public string KeyId { get { Check(); return SealedFile.SaltId(_slot.Salt); } }

    public bool VerifyPassword(string password)
    {
        Check();
        if (!SealedFile.TryUnwrap(_slot, password, out var key)) return false;
        CryptographicOperations.ZeroMemory(key);
        return true;
    }

    /// <summary>連資料金鑰一起換，並刪除仍可用舊密碼開啟的備份。</summary>
    /// <returns>密碼已變更，但有後續工作沒完成時的說明；null 表示全部完成。</returns>
    /// <param name="data">一併換成這份內容；null 表示不變。</param>
    public string? ChangePassword(string newPassword, VaultData? data = null)
    {
        Check();
        PasswordRule.Check(newPassword);
        var key = RandomNumberGenerator.GetBytes(SealedFile.KeySize);
        var slot = _store.NewSlot(newPassword, key);
        var audit = _store.ReadAudit(_key);
        _store.Write(data ?? _data, key, slot);
        CryptographicOperations.ZeroMemory(_key);
        (_key, _slot, _data) = (key, slot, data ?? _data);
        var warnings = new List<string>();
        if (!_store.TryDeleteBackups(0)) warnings.Add(T("部分舊備份無法刪除，仍可用舊密碼開啟"));
        try { if (audit.Count > 0) _store.WriteAudit(audit, _key, _slot); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { warnings.Add(T("使用紀錄無法轉換，之後會重新開始")); }
        return warnings.Count == 0 ? null : string.Join(T("；"), warnings);
    }

    /// <summary>使用紀錄，舊到新。</summary>
    public IReadOnlyList<AuditRecord> ReadAudit() { Check(); return _store.ReadAudit(_key); }

    public void AppendAudit(AuditRecord record)
    {
        Check();
        _store.WriteAudit([.. _store.ReadAudit(_key), record], _key, _slot);
    }

    /// <summary>補上執行結果；原紀錄已不在時不做事。</summary>
    public void UpdateAudit(AuditRecord old, AuditRecord updated)
    {
        Check();
        var records = _store.ReadAudit(_key);
        var i = records.FindLastIndex(r => r.At == old.At && r.Source == old.Source && r.Request.Key == old.Request.Key);
        if (i < 0) return;
        records[i] = updated;
        _store.WriteAudit(records, _key, _slot);
    }

    public byte[] CopyDataKey() { Check(); return [.. _key]; }

    void Check() => ObjectDisposedException.ThrowIf(_disposed, this);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CryptographicOperations.ZeroMemory(_key);
        _data = VaultData.CreateDefault();
    }
}
