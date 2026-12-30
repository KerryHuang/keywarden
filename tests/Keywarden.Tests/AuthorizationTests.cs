using System.Collections.Immutable;
using System.Text;
using Keywarden.Core.Broker;
using Keywarden.Core.Transfer;
using Keywarden.Core.Vault;

namespace Keywarden.Tests;

public sealed class AuthorizationTests
{
    static readonly DateTimeOffset Now = new(2026, 12, 29, 9, 0, 0, TimeSpan.Zero);
    static readonly VaultData Data = VaultData.CreateDefault()
        .Upsert(new("", "DB", "Dev", "h", "a", "p", "", Now)).Upsert(new("", "DB", "PRD", "h", "a", "p", "", Now));

    static UseRequest Request(VaultData data, int entry = 0, string args = "run", string cwd = "/w", string variable = "DB_PASSWORD") =>
        UseRequest.For(data.Entries[entry], "/bin/tool", [args], cwd, new Dictionary<string, string> { [variable] = "password" });

    static readonly VaultData Authorized = Data.Authorize(Request(Data), Now);

    [Fact]
    public void 沒有授權欄位的舊檔可開啟()
    {
        var json = Encoding.UTF8.GetString(Data.ToJson()).Replace(",\"Authorizations\":[]", "");
        Assert.DoesNotContain("Authorizations", json);
        Assert.Empty(VaultData.FromJson(Encoding.UTF8.GetBytes(json)).Authorizations);
    }

    [Fact]
    public void 授權存檔後仍有效()
    {
        var back = VaultData.FromJson(Authorized.ToJson());
        Assert.True(back.IsAuthorized(Request(back)));
    }

    [Fact]
    public void 任一欄位不同就不算已授權()
    {
        Assert.False(Data.IsAuthorized(Request(Data)));
        Assert.True(Authorized.IsAuthorized(Request(Authorized)));
        Assert.False(Authorized.IsAuthorized(Request(Authorized, args: "run2")));
        Assert.False(Authorized.IsAuthorized(Request(Authorized, cwd: "/w2")));
        Assert.False(Authorized.IsAuthorized(Request(Authorized, variable: "OTHER")));
        Assert.False(Authorized.IsAuthorized(Request(Authorized) with { Executable = "/bin/other" }));
        Assert.False(Authorized.IsAuthorized(Request(Authorized) with { Arguments = ["ru", "n"] }));
    }

    [Fact]
    public void 改類別仍有效() =>
        Assert.True(Authorized.Upsert(Authorized.Entries[0] with { Category = "SQL" }).IsAuthorized(Request(Authorized)));

    [Fact]
    public void 只換密碼仍有效()
    {
        var d = Authorized.Upsert(Authorized.Entries[0] with { Password = "new" });
        Assert.True(d.IsAuthorized(Request(d)));
    }

    [Theory, InlineData("host"), InlineData("account"), InlineData("environment")]
    public void 主機帳號環境變更後失效(string field)
    {
        var e = Authorized.Entries[0];
        var d = Authorized.Upsert(field switch { "host" => e with { Host = "h2" }, "account" => e with { Account = "a2" }, _ => e with { Environment = "Staging" } });
        Assert.False(d.IsAuthorized(Request(d)));
    }

    [Fact]
    public void 每次都要核准的環境不能授權且既有授權無效()
    {
        Assert.Throws<VaultRuleException>(() => Data.Authorize(Request(Data, 1), Now));
        var strict = Authorized.UpsertEnvironment("Dev", new("Dev", "#000000", true));
        Assert.False(strict.IsAuthorized(Request(strict)));
    }

    [Fact]
    public void 帳密內容與核准當時不同不能授權()
    {
        var old = Request(Data);
        Assert.Throws<VaultRuleException>(() => Data.Upsert(Data.Entries[0] with { Host = "h2" }).Authorize(old, Now));
        Assert.Throws<VaultRuleException>(() => Data.Delete(Data.Entries[0].Id, Now).Authorize(old, Now));
    }

    [Fact]
    public void 重複授權只留一筆且可撤銷()
    {
        var d = Authorized.Authorize(Request(Authorized), Now);
        d = d.Revoke(Assert.Single(d.Authorizations).Id);
        Assert.False(d.IsAuthorized(Request(d)));
    }

    [Fact]
    public void 環境改名不會遺失其他授權()
    {
        var d = Authorized.UpsertEnvironment("Staging", new("STG", "#000000", false));
        Assert.True(d.IsAuthorized(Request(d)));
    }

    [Fact]
    public void 刪除帳密一併刪除授權() {
        var deleted = Authorized.Delete(Authorized.Entries[0].Id, Now);
        Assert.Empty(deleted.Authorizations);
        Assert.Empty(deleted.Restore(deleted.Deleted[0].Entry.Id, Now).Authorizations);
    }

    [Fact]
    public void 匯出不含授權()
    {
        var file = EncryptedExport.Write(Authorized, "file password 1", new(8192, 1));
        var plain = SealedFile.OpenWithPassword(FileKind.Export, file, "file password 1").Plain;
        Assert.DoesNotContain("/bin/tool", Encoding.UTF8.GetString(plain));
    }
}
