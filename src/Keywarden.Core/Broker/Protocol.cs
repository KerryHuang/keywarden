using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Keywarden.Core.Broker;

/// <summary>kw 送給 App 的要求；每條連線一個。</summary>
[JsonPolymorphic, JsonDerivedType(typeof(ListCredentials), "list"), JsonDerivedType(typeof(RunCommand), "run")]
public abstract record ClientMessage;
public sealed record ListCredentials(string? Environment) : ClientMessage;
/// <param name="Variables">環境變數名稱對應欄位（host、account、password）。</param>
/// <param name="Source">呼叫端自報的名稱，無法驗證。</param>
public sealed record RunCommand(string Credential, string Executable, string[] Arguments, string WorkingDirectory,
    Dictionary<string, string> Variables, Dictionary<string, string> CallerEnvironment, string Source) : ClientMessage;

/// <summary>App 的回應。刻意沒有任何能攜帶帳號或密碼的欄位。</summary>
[JsonPolymorphic, JsonDerivedType(typeof(CredentialList), "list"), JsonDerivedType(typeof(Output), "output"),
 JsonDerivedType(typeof(Exited), "exited"), JsonDerivedType(typeof(Failed), "failed")]
public abstract record ServerMessage;
public sealed record CredentialInfo(string Id, string Name, string Environment, string Host, string Description)
{
    /// <summary>不放在建構子：舊版送來的訊息沒有這個欄位。</summary>
    public string Category { get; init; } = "";
}
public sealed record CredentialList(CredentialInfo[] Items) : ServerMessage;
public sealed record Output(bool Error, byte[] Data) : ServerMessage;
public sealed record Exited(int Code) : ServerMessage;
public sealed record Failed(BrokerError Error, string Message) : ServerMessage;

/// <summary>數值就是 kw 的結束碼。</summary>
public enum BrokerError { NotRunning = 120, Locked = 121, Denied = 122, TimedOut = 123, NotFound = 124, Invalid = 125 }

/// <summary>int32 長度加 JSON。</summary>
public static class Wire
{
    const int MaxLength = 4 * 1024 * 1024;
    static readonly JsonSerializerOptions Json = new() { RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true };

    // macOS 的 pipe 是暫存目錄下的 socket，路徑長度有限，所以用短雜湊
    public static string PipeName(string directory) =>
        "keywarden-broker-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(directory))))[..12];

    public static async Task WriteAsync<T>(Stream stream, T message, CancellationToken cancel)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        if (body.Length > MaxLength) throw new InvalidDataException(Lang.T("訊息過大"));
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, body.Length);
        body.CopyTo(frame, 4);
        await stream.WriteAsync(frame, cancel);
        await stream.FlushAsync(cancel);
    }

    /// <summary>對方已斷線時回傳 null；格式不符時拋 <see cref="InvalidDataException"/>。</summary>
    public static async Task<T?> ReadAsync<T>(Stream stream, CancellationToken cancel) where T : class
    {
        var header = new byte[4];
        if (await stream.ReadAtLeastAsync(header, 4, false, cancel) < 4) return null;
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is < 0 or > MaxLength) throw new InvalidDataException(Lang.T("訊息長度不合理"));
        var body = new byte[length];
        if (await stream.ReadAtLeastAsync(body, length, false, cancel) < length) return null;
        try { return JsonSerializer.Deserialize<T>(body, Json) ?? throw new InvalidDataException(Lang.T("訊息是空的")); }
        catch (Exception e) when (e is JsonException or NotSupportedException) { throw new InvalidDataException(Lang.T("訊息格式不符")); }
    }
}
