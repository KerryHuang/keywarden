using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Keywarden.Core.Vault;

namespace Keywarden.Core.Keys;

/// <summary>
/// 用 <see cref="IUserKey"/> 的秘密包住資料金鑰。檔案外流或換一台電腦都解不開。
/// 會等使用者驗證的方法不能在 UI 執行緒呼叫。
/// </summary>
public sealed class HelloUnlock(IUserKey key, string path)
{
    const int Version = 1;
    static readonly JsonSerializerOptions Json = new() { RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true };

    sealed record Content(int Version, string Platform, byte[] State, byte[] Nonce, byte[] Wrapped);

    /// <summary>有開啟；不代表金鑰還有效。</summary>
    public bool Enabled => File.Exists(path);

    public UserKeyStatus Status() => key.Status();

    /// <summary>成功時已確認檔案能解開；失敗時恢復成沒有開啟。</summary>
    public void Enable(ReadOnlySpan<byte> dataKey, string reason, CancellationToken cancel)
    {
        Disable();
        try
        {
            var (state, secret) = key.Create(reason, cancel);
            if (cancel.IsCancellationRequested) // 系統視窗關不掉，取消後使用者才通過
            {
                CryptographicOperations.ZeroMemory(secret);
                throw new UserKeyException(UserKeyError.Canceled);
            }
            Write(dataKey, state, secret);
        }
        catch
        {
            Disable();
            throw;
        }
    }

    /// <summary>換成新的資料金鑰，硬體金鑰不變。失敗時檔案不變，呼叫的人要自己關閉。</summary>
    public void Rewrap(ReadOnlySpan<byte> dataKey, string reason, CancellationToken cancel)
    {
        var state = Read().State;
        Write(dataKey, state, key.Derive(state, reason, cancel));
    }

    /// <summary>驗證後取回資料金鑰，用完要清除。</summary>
    public byte[] Load(string reason, CancellationToken cancel)
    {
        var content = Read();
        var secret = key.Derive(content.State, reason, cancel);
        try { return Unwrap(content, secret); }
        finally { CryptographicOperations.ZeroMemory(secret); }
    }

    public void Disable()
    {
        File.Delete(path);
        key.Delete();
    }

    void Write(ReadOnlySpan<byte> dataKey, byte[] state, byte[] secret)
    {
        byte[] check = [];
        try
        {
            var nonce = RandomNumberGenerator.GetBytes(SealedFile.NonceSize);
            var content = new Content(Version, key.Platform, state, nonce, SealedFile.Encrypt(secret, nonce, dataKey, Aad(state)));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            AtomicFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(content, Json));
            check = Unwrap(Read(), secret);
            if (!CryptographicOperations.FixedTimeEquals(check, dataKey)) throw new UserKeyException(UserKeyError.Lost);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(check);
            CryptographicOperations.ZeroMemory(secret);
        }
    }

    Content Read()
    {
        try
        {
            var content = JsonSerializer.Deserialize<Content>(File.ReadAllBytes(path), Json);
            if (content is { Version: Version, State.Length: > 0, Nonce.Length: SealedFile.NonceSize, Wrapped.Length: SealedFile.KeySize + SealedFile.TagSize }
                && content.Platform == key.Platform) return content;
        }
        catch (Exception e) when (e is JsonException or FormatException or FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new UserKeyException(UserKeyError.Unavailable); }
        throw new UserKeyException(UserKeyError.Lost);
    }

    byte[] Unwrap(Content content, byte[] secret)
    {
        try { return SealedFile.Decrypt(secret, content.Nonce, content.Wrapped, Aad(content.State), ""); }
        catch (SealedFileException) { throw new UserKeyException(UserKeyError.Lost); }
    }

    byte[] Aad(byte[] state) => [.. Encoding.UTF8.GetBytes($"keywarden-hello-{Version}\0{key.Platform}\0"), .. state];
}
