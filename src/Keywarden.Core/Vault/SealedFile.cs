using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NSec.Cryptography;

namespace Keywarden.Core.Vault;

/// <summary>Argon2id 參數；平行度固定為 1。</summary>
public sealed record KdfParams(int MemoryKiB, int Passes)
{
    public static readonly KdfParams Default = new(65536, 3);
}

/// <summary>以密碼包住資料金鑰所需的全部資訊。</summary>
public sealed record KeySlot(KdfParams Kdf, byte[] Salt, byte[] Nonce, byte[] WrappedKey)
{
    public static KeySlot Create(string password, ReadOnlySpan<byte> dataKey, KdfParams kdf)
    {
        var salt = RandomNumberGenerator.GetBytes(SealedFile.SaltSize);
        var nonce = RandomNumberGenerator.GetBytes(SealedFile.NonceSize);
        var wrapping = SealedFile.Derive(password, salt, kdf);
        try { return new(kdf, salt, nonce, SealedFile.Encrypt(wrapping, nonce, dataKey, default)); }
        finally { CryptographicOperations.ZeroMemory(wrapping); }
    }
}

public sealed record OpenedFile(byte[] Plain, byte[] DataKey, KeySlot Slot);

public enum FileKind { Vault, Export, Audit }

public sealed class SealedFileException(string message) : Exception(message);

/// <summary>
/// 格式：4 bytes 識別碼、int32 LE 檔頭長度、JSON 檔頭、密文＋tag。
/// 密文之前的所有 bytes 都是 associated data，所以檔頭被改也會開啟失敗。
/// </summary>
public static class SealedFile
{
    internal const int SaltSize = 16, NonceSize = 12, TagSize = 16, KeySize = 32;
    const int PrefixSize = 8, MaxHeaderSize = 4096;

    static readonly JsonSerializerOptions Json = new() { RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true };

    sealed record Header(KdfParams Kdf, byte[] Salt, byte[] KeyNonce, byte[] WrappedKey, byte[] BodyNonce);

    public static byte[] Seal(FileKind kind, ReadOnlySpan<byte> plain, ReadOnlySpan<byte> dataKey, KeySlot slot)
    {
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var header = JsonSerializer.SerializeToUtf8Bytes(new Header(slot.Kdf, slot.Salt, slot.Nonce, slot.WrappedKey, nonce), Json);
        var aad = new byte[PrefixSize + header.Length];
        Magic(kind).CopyTo(aad);
        BinaryPrimitives.WriteInt32LittleEndian(aad.AsSpan(4), header.Length);
        header.CopyTo(aad, PrefixSize);
        return [.. aad, .. Encrypt(dataKey, nonce, plain, aad)];
    }

    public static OpenedFile OpenWithPassword(FileKind kind, byte[] file, string password)
    {
        var (header, headerEnd) = ReadHeader(kind, file);
        if (!TryUnwrap(new(header.Kdf, header.Salt, header.KeyNonce, header.WrappedKey), password, out var dataKey))
            throw new SealedFileException(T("密碼錯誤，或檔案已損壞"));
        return Open(header, headerEnd, file, dataKey);
    }

    public static OpenedFile OpenWithKey(FileKind kind, byte[] file, ReadOnlySpan<byte> dataKey)
    {
        var (header, headerEnd) = ReadHeader(kind, file);
        if (dataKey.Length != KeySize) throw new SealedFileException(T("金鑰長度不符"));
        return Open(header, headerEnd, file, dataKey.ToArray());
    }

    internal static bool TryUnwrap(KeySlot slot, string password, out byte[] dataKey)
    {
        var wrapping = Derive(password, slot.Salt, slot.Kdf);
        try { dataKey = Decrypt(wrapping, slot.Nonce, slot.WrappedKey, default, ""); return true; }
        catch (SealedFileException) { dataKey = []; return false; }
        finally { CryptographicOperations.ZeroMemory(wrapping); }
    }

    static OpenedFile Open(Header h, int headerEnd, byte[] file, byte[] dataKey)
    {
        try
        {
            var plain = Decrypt(dataKey, h.BodyNonce, file.AsSpan(headerEnd), file.AsSpan(0, headerEnd), T("金鑰不符，或檔案已損壞"));
            return new(plain, dataKey, new(h.Kdf, h.Salt, h.KeyNonce, h.WrappedKey));
        }
        catch
        {
            CryptographicOperations.ZeroMemory(dataKey);
            throw;
        }
    }

    /// <summary>只看檔頭，不需要密碼；種類不符或檔頭損壞時丟 <see cref="SealedFileException"/>。</summary>
    public static void CheckKind(FileKind kind, ReadOnlySpan<byte> file) => ReadHeader(kind, file);

    /// <summary>辨識檔案用哪一個主密碼封存的，不需要密碼：鹽只在建立與變更主密碼時更換，也本來就是明文。不是保管檔時為 null。</summary>
    /// <param name="file">整個檔案，或開頭至少 <see cref="KeyIdLength"/> bytes。</param>
    public static string? KeyId(ReadOnlySpan<byte> file)
    {
        try { return SaltId(ReadHeader(FileKind.Vault, file).Item1.Salt); } catch (SealedFileException) { return null; }
    }

    internal const int KeyIdLength = PrefixSize + MaxHeaderSize + TagSize;
    internal static string SaltId(byte[] salt) => Convert.ToHexString(salt);

    static (Header, int End) ReadHeader(FileKind kind, ReadOnlySpan<byte> file)
    {
        if (file.Length < PrefixSize || !file[..4].SequenceEqual(Magic(kind)))
            throw new SealedFileException(kind == FileKind.Export ? T("這不是 keywarden 匯出檔，或檔案已損壞") : T("這不是 keywarden 保管檔，或檔案已損壞"));
        var length = BinaryPrimitives.ReadInt32LittleEndian(file[4..]);
        if (length is <= 0 or > MaxHeaderSize || file.Length < PrefixSize + length + TagSize) throw new SealedFileException(T("檔案不完整或已損壞"));
        Header header;
        try { header = JsonSerializer.Deserialize<Header>(file.Slice(PrefixSize, length), Json) ?? throw new JsonException(); }
        catch (Exception e) when (e is JsonException or FormatException or NotSupportedException) { throw new SealedFileException(T("檔頭已損壞")); }
        if (header.Kdf.MemoryKiB is < 8 or > 1048576 || header.Kdf.Passes is < 1 or > 10)
            throw new SealedFileException(T("金鑰推導參數超出允許範圍，檔案可能已損壞"));
        if (header.Salt.Length != SaltSize || header.KeyNonce.Length != NonceSize || header.BodyNonce.Length != NonceSize || header.WrappedKey.Length != KeySize + TagSize)
            throw new SealedFileException(T("檔頭已損壞"));
        return (header, PrefixSize + length);
    }

    static ReadOnlySpan<byte> Magic(FileKind kind) => kind switch { FileKind.Vault => "KWV1"u8, FileKind.Export => "KWX1"u8, _ => "KWA1"u8 };

    // macOS 輸入法可能送出 NFD，先正規化，同一個密碼在兩個平台才會得到同一把金鑰
    internal static byte[] Derive(string password, byte[] salt, KdfParams kdf)
    {
        var bytes = Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormC));
        try
        {
            return new Argon2id(new Argon2Parameters { DegreeOfParallelism = 1, MemorySize = kdf.MemoryKiB, NumberOfPasses = kdf.Passes })
                .DeriveBytes(bytes, salt, KeySize);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal static byte[] Encrypt(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> plain, ReadOnlySpan<byte> aad)
    {
        var output = new byte[plain.Length + TagSize];
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plain, output.AsSpan(0, plain.Length), output.AsSpan(plain.Length), aad);
        return output;
    }

    internal static byte[] Decrypt(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> cipher, ReadOnlySpan<byte> aad, string error)
    {
        var plain = new byte[cipher.Length - TagSize];
        using var aes = new AesGcm(key, TagSize);
        try { aes.Decrypt(nonce, cipher[..^TagSize], cipher[^TagSize..], plain, aad); }
        catch (CryptographicException) { throw new SealedFileException(error); }
        return plain;
    }
}
