using System.Security.Cryptography;
using Keywarden.Core.Vault;

namespace Keywarden.Core.Transfer;

/// <summary>可跨平台搬移的加密匯出檔，格式與保管檔相同但識別碼不同。</summary>
public static class EncryptedExport
{
    public static byte[] Write(VaultData data, string password, KdfParams kdf)
    {
        PasswordRule.Check(password);
        var key = RandomNumberGenerator.GetBytes(SealedFile.KeySize);
        var plain = (data with { Authorizations = [], Deleted = [] }).ToJson(); // 授權只屬於這台電腦；已刪除的不該跟著流出去
        try { return SealedFile.Seal(FileKind.Export, plain, key, KeySlot.Create(password, key, kdf)); }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public static ImportSource Read(byte[] file, string password)
    {
        var opened = SealedFile.OpenWithPassword(FileKind.Export, file, password);
        try
        {
            var data = VaultData.FromJson(opened.Plain);
            return new([.. data.Entries.Select((e, i) => new ImportRow(i + 1, e))], data.Environments);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(opened.Plain);
            CryptographicOperations.ZeroMemory(opened.DataKey);
        }
    }
}
