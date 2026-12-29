using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Keywarden.Core.Vault;

namespace Keywarden.Core.Broker;

/// <summary>
/// 一次使用帳密的完整內容，也是授權比對的單位。包含主機、帳號、環境的當時內容，
/// 所以帳密改指到別處後，舊授權自然失效。不含密碼。
/// </summary>
public sealed record UseRequest(string EntryId, string Name, string Environment, string Host, string Account,
    string Executable, ImmutableArray<string> Arguments, string WorkingDirectory, ImmutableSortedDictionary<string, string> Variables)
{
    public static UseRequest For(CredentialEntry e, string executable, IEnumerable<string> arguments, string workingDirectory, IReadOnlyDictionary<string, string> variables) =>
        new(e.Id, e.Name, e.Environment, e.Host, e.Account, executable, [.. arguments], workingDirectory, variables.ToImmutableSortedDictionary(StringComparer.Ordinal));

    /// <summary>逐欄序列化成 JSON，欄位之間不會混淆（例如兩個參數與一個含空白的參數）。</summary>
    [JsonIgnore]
    public string Key => JsonSerializer.Serialize(new object[]
    {
        EntryId, Name, Environment, Host, Account, Executable, Arguments, WorkingDirectory,
        Variables.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => new[] { v.Key, v.Value }),
    });
}

/// <summary>使用者事先授權的要求，長期有效直到撤銷。</summary>
public sealed record StandingAuthorization(string Id, UseRequest Request, DateTimeOffset CreatedAt);

public enum UseOutcome { Allowed, AllowedForHour, UsedAuthorization, Denied, TimedOut, Failed }

public sealed record AuditRecord(DateTimeOffset At, string Source, UseRequest Request, UseOutcome Outcome, int? ExitCode);
