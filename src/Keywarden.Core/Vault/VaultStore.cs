using System.Globalization;
using System.Security.Cryptography;

namespace Keywarden.Core.Vault;

public static class PasswordRule
{
    public const int MinLength = 12;
    public static void Check(string password)
    {
        if (password.Length < MinLength) throw new VaultRuleException($"密碼至少 {MinLength} 字元");
    }
}

public sealed record BackupInfo(string Path, DateTimeOffset CreatedAt);

/// <summary>保管檔的存取。寫入一律先寫暫存檔再置換，並保留最近幾份加密備份。</summary>
public sealed class VaultStore(string directory, KdfParams kdf, TimeProvider time)
{
    const int KeepBackups = 5;
    const string Stamp = "yyyyMMddHHmmssfff";

    public string FilePath => Path.Combine(directory, "vault.kwv");
    string BackupDirectory => Path.Combine(directory, "backups");

    public bool Exists => File.Exists(FilePath);

    public VaultSession Create(string password)
    {
        PasswordRule.Check(password);
        if (Exists) throw new InvalidOperationException("保管檔已存在");
        var key = RandomNumberGenerator.GetBytes(SealedFile.KeySize);
        var slot = KeySlot.Create(password, key, kdf);
        var data = VaultData.CreateDefault();
        Write(data, key, slot);
        return new(this, data, key, slot);
    }

    public VaultSession Unlock(string password) => ToSession(SealedFile.OpenWithPassword(FileKind.Vault, ReadFile(), password));

    public VaultSession UnlockWithKey(ReadOnlySpan<byte> dataKey) => ToSession(SealedFile.OpenWithKey(FileKind.Vault, ReadFile(), dataKey));

    /// <summary>新到舊。</summary>
    public IReadOnlyList<BackupInfo> ListBackups() => !Directory.Exists(BackupDirectory) ? [] :
        [.. from path in Directory.EnumerateFiles(BackupDirectory, "vault-*.kwv")
            let created = ParseStamp(path)
            where created is not null
            orderby created descending
            select new BackupInfo(path, created.Value)];

    /// <summary>現有的檔案改名保留，不刪除。</summary>
    public void RestoreBackup(BackupInfo backup)
    {
        var temp = FilePath + ".tmp";
        File.Copy(backup.Path, temp, true);
        if (Exists) File.Move(FilePath, UniquePath(directory, "vault.damaged-"));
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
            File.Copy(FilePath, UniquePath(BackupDirectory, "vault-"));
        }
        File.Move(temp, FilePath, true);
        DeleteBackups(KeepBackups);
    }

    internal void DeleteBackups(int keep)
    {
        foreach (var old in ListBackups().Skip(keep)) File.Delete(old.Path);
    }

    byte[] ReadFile()
    {
        try { return File.ReadAllBytes(FilePath); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { throw new SealedFileException("找不到保管檔"); }
    }

    VaultSession ToSession(OpenedFile opened)
    {
        try { return new(this, VaultData.FromJson(opened.Plain), opened.DataKey, opened.Slot); }
        finally { CryptographicOperations.ZeroMemory(opened.Plain); }
    }

    string UniquePath(string folder, string prefix)
    {
        for (var at = time.GetUtcNow(); ; at = at.AddMilliseconds(1))
        {
            var path = Path.Combine(folder, prefix + at.ToString(Stamp, CultureInfo.InvariantCulture) + ".kwv");
            if (!File.Exists(path)) return path;
        }
    }

    static DateTimeOffset? ParseStamp(string path) =>
        DateTimeOffset.TryParseExact(Path.GetFileNameWithoutExtension(path)["vault-".Length..], Stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;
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

    public bool VerifyPassword(string password)
    {
        Check();
        if (!SealedFile.TryUnwrap(_slot, password, out var key)) return false;
        CryptographicOperations.ZeroMemory(key);
        return true;
    }

    /// <summary>連資料金鑰一起換，並刪除仍可用舊密碼開啟的備份。</summary>
    public void ChangePassword(string newPassword)
    {
        Check();
        PasswordRule.Check(newPassword);
        var key = RandomNumberGenerator.GetBytes(SealedFile.KeySize);
        var slot = _store.NewSlot(newPassword, key);
        _store.Write(_data, key, slot);
        CryptographicOperations.ZeroMemory(_key);
        (_key, _slot) = (key, slot);
        _store.DeleteBackups(0);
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
