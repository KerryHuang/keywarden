using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Keywarden.Core.Broker;

namespace Keywarden.Core.Vault;

public sealed record CredentialEntry(string Id, string Name, string Environment, string Host,
    string Account, string Password, string Description, DateTimeOffset UpdatedAt)
{
    /// <summary>選填，空字串表示未分類。不放在建構子：舊保管檔沒有這個欄位，要能照常開啟。</summary>
    public string Category { get; init; } = "";

    // record 預設會印出所有欄位，包含密碼
    public override string ToString() => $"CredentialEntry {Id}";
}

/// <param name="AlwaysAsk">每次使用都要核准，不能限時允許或事先授權。</param>
public sealed record EnvironmentDef(string Name, string Color, bool AlwaysAsk);

/// <summary>違反資料規則；訊息可直接顯示給使用者。</summary>
public sealed class VaultRuleException(string message) : Exception(message);

/// <summary>判斷兩筆帳密是否為同一筆的鍵值。</summary>
public static class EntryKey
{
    public static string Of(CredentialEntry e) =>
        string.Join('\u001f', Normalize(e.Name), Normalize(e.Environment), Normalize(e.Host), Normalize(e.Account));

    // macOS 可能送出 NFD，要與 NFC 視為相同
    public static string Normalize(string s) => s.Trim().Normalize(NormalizationForm.FormC).ToUpperInvariant();
}

/// <summary>保管檔的全部內容；不可變，每次修改回傳新的一份。</summary>
public sealed record VaultData(ImmutableArray<CredentialEntry> Entries, ImmutableArray<EnvironmentDef> Environments)
{
    /// <summary>不放在建構子：較早建立的保管檔沒有這個欄位，要能照常開啟。</summary>
    public ImmutableArray<StandingAuthorization> Authorizations { get; init; } = [];

    [JsonIgnore]
    public IReadOnlyList<string> EnvironmentNames => [.. Environments.Select(e => e.Name)];

    /// <summary>目前用到的類別，不含未分類。</summary>
    [JsonIgnore]
    public IReadOnlyList<string> Categories => [.. Entries.Select(e => e.Category).Where(c => EntryKey.Normalize(c).Length > 0).DistinctBy(EntryKey.Normalize).Order(StringComparer.CurrentCultureIgnoreCase)];

    const string IdAlphabet = "abcdefghjkmnpqrstuvwxyz23456789";
    static readonly JsonSerializerOptions Json = new() { RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true };

    public static VaultData CreateDefault() => new([], [new("PRD", "#D13438", true), new("Staging", "#C27A00", false), new("Dev", "#107C10", false)]);

    /// <summary>Id 為空字串表示新增，否則更新既有的那一筆。</summary>
    public VaultData Upsert(CredentialEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Name)) throw new VaultRuleException(T("名稱不能空白"));
        if (string.IsNullOrWhiteSpace(entry.Environment)) throw new VaultRuleException(T("環境不能空白"));
        var env = FindEnvironment(entry.Environment) ?? throw new VaultRuleException(T("沒有「{0}」這個環境", entry.Environment.Trim()));
        var category = entry.Category.Trim();
        // 只差大小寫或組字方式時沿用既有寫法；自己這筆不算，才能改掉唯一一筆的寫法
        category = Entries.FirstOrDefault(e => e.Id != entry.Id && EntryKey.Normalize(e.Category) == EntryKey.Normalize(category))?.Category ?? category;
        entry = entry with { Name = entry.Name.Trim(), Environment = env.Name, Category = category };
        var key = EntryKey.Of(entry);
        if (Entries.Any(e => e.Id != entry.Id && EntryKey.Of(e) == key)) throw new VaultRuleException(T("已經有名稱、環境、主機、帳號都相同的帳密"));
        if (entry.Id.Length == 0) return this with { Entries = Entries.Add(entry with { Id = NewId() }) };
        return this with { Entries = Entries.SetItem(IndexOf(entry.Id), entry) };
    }

    public VaultData Remove(string id) => this with { Entries = Entries.RemoveAt(IndexOf(id)), Authorizations = Authorizations.RemoveAll(a => a.Request.EntryId == id) };

    public VaultData Authorize(UseRequest request, DateTimeOffset at)
    {
        if (!Matches(request)) throw new VaultRuleException(T("這筆帳密的主機、帳號或環境已變更，不能用舊紀錄授權"));
        if (FindEnvironment(request.Environment)!.AlwaysAsk) throw new VaultRuleException(T("「{0}」設為每次都要核准，不能事先授權", request.Environment));
        if (IsAuthorized(request)) return this;
        return this with { Authorizations = Authorizations.Add(new(Guid.NewGuid().ToString("N"), request, at)) };
    }

    public VaultData Revoke(string id) => this with { Authorizations = Authorizations.RemoveAll(a => a.Id == id) };

    /// <summary>要求必須與目前的帳密內容一致，且環境沒有設為每次都要核准。</summary>
    public bool IsAuthorized(UseRequest request) =>
        CanAuthorize(request) && Authorizations.Any(a => a.Request.Key == request.Key);

    /// <summary>要求與目前的帳密內容一致，而且環境允許不必每次詢問。</summary>
    public bool CanAuthorize(UseRequest request) => Matches(request) && !FindEnvironment(request.Environment)!.AlwaysAsk;

    bool Matches(UseRequest r) =>
        Entries.Any(e => e.Id == r.EntryId && e.Name == r.Name && e.Environment == r.Environment && e.Host == r.Host && e.Account == r.Account);

    /// <summary>oldName 為 null 表示新增；改名時一併更新使用它的帳密。</summary>
    public VaultData UpsertEnvironment(string? oldName, EnvironmentDef env)
    {
        if (string.IsNullOrWhiteSpace(env.Name)) throw new VaultRuleException(T("環境名稱不能空白"));
        env = env with { Name = env.Name.Trim() };
        var old = oldName is null ? null : FindEnvironment(oldName) ?? throw new VaultRuleException(T("沒有「{0}」這個環境", oldName));
        if (FindEnvironment(env.Name) is { } same && same != old) throw new VaultRuleException(T("已經有「{0}」這個環境", same.Name));
        if (old is null) return this with { Environments = Environments.Add(env) };
        return this with { Entries = [.. Entries.Select(e => e.Environment == old.Name ? e with { Environment = env.Name } : e)], Environments = Environments.Replace(old, env) };
    }

    public VaultData RemoveEnvironment(string name)
    {
        var env = FindEnvironment(name) ?? throw new VaultRuleException(T("沒有「{0}」這個環境", name));
        var used = Entries.Count(e => e.Environment == env.Name);
        if (used > 0) throw new VaultRuleException(T("「{0}」還有 {1} 筆帳密，不能刪除", env.Name, used));
        return this with { Environments = Environments.Remove(env) };
    }

    /// <param name="category">null 表示全部，空字串表示未分類。</param>
    public IEnumerable<CredentialEntry> Search(string text, string? environment, string? category = null)
    {
        var (needle, wanted) = (EntryKey.Normalize(text), category is null ? null : EntryKey.Normalize(category));
        return Entries.Where(e => (environment is null || e.Environment == environment) && (wanted is null || EntryKey.Normalize(e.Category) == wanted)
            && (needle.Length == 0 || new[] { e.Name, e.Category, e.Host, e.Account, e.Description }.Any(v => EntryKey.Normalize(v).Contains(needle, StringComparison.Ordinal))));
    }

    public EnvironmentDef? FindEnvironment(string name) => Environments.FirstOrDefault(e => EntryKey.Normalize(e.Name) == EntryKey.Normalize(name));

    public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(this, Json);

    public static VaultData FromJson(ReadOnlySpan<byte> json)
    {
        VaultData? data;
        // 例外訊息可能夾帶內容片段，不往外傳
        try { data = JsonSerializer.Deserialize<VaultData>(json, Json); }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { throw new VaultRuleException(T("資料內容不完整或格式錯誤")); }
        if (data is null || data.Entries.IsDefault || data.Environments.IsDefault || data.Authorizations.IsDefault
            || data.Entries.Any(e => e is null || data.FindEnvironment(e.Environment) is null) || data.Entries.DistinctBy(e => e.Id).Count() != data.Entries.Length)
            throw new VaultRuleException(T("資料內容不完整或格式錯誤"));
        return data;
    }

    int IndexOf(string id)
    {
        for (var i = 0; i < Entries.Length; i++) if (Entries[i].Id == id) return i;
        throw new VaultRuleException(T("這筆帳密已不存在"));
    }

    string NewId()
    {
        while (true)
        {
            var id = RandomNumberGenerator.GetString(IdAlphabet, 6);
            if (Entries.All(e => e.Id != id)) return id;
        }
    }
}
