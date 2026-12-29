using System.Text;
using Keywarden.Core.Vault;

namespace Keywarden.Tests;

public sealed class VaultDataTests
{
    static readonly DateTimeOffset Now = new(2026, 12, 29, 9, 0, 0, TimeSpan.Zero);

    static CredentialEntry Entry(string name = "資料庫", string env = "Staging", string host = "db.example", string account = "app",
        string password = "p@ss", string description = "", string id = "") => new(id, name, env, host, account, password, description, Now);

    static VaultData With(params CredentialEntry[] entries) => entries.Aggregate(VaultData.CreateDefault(), (d, e) => d.Upsert(e));

    [Fact]
    public void 預設環境() => Assert.Equal(
        [("PRD", "#D13438", true), ("Staging", "#C27A00", false), ("Dev", "#107C10", false)],
        VaultData.CreateDefault().Environments.Select(e => (e.Name, e.Color, e.AlwaysAsk)));

    [Fact]
    public void 新增時產生不重複的短識別碼()
    {
        var ids = With([.. Enumerable.Range(0, 200).Select(i => Entry(name: $"n{i}"))]).Entries.Select(e => e.Id).ToList();
        Assert.Equal(200, ids.Distinct().Count());
        Assert.All(ids, id => Assert.Matches("^[a-z2-9]{6}$", id));
    }

    [Theory, InlineData("db", " DB "), InlineData("caf\u00e9", "cafe\u0301")]
    public void 名稱視為相同時拒絕新增(string first, string second)
    {
        var data = With(Entry(name: first));
        Assert.Throws<VaultRuleException>(() => data.Upsert(Entry(name: second, env: "staging", host: "DB.example ", account: "APP")));
    }

    [Theory, InlineData("資料庫2", "Staging", "db.example", "app"), InlineData("資料庫", "Dev", "db.example", "app"),
     InlineData("資料庫", "Staging", "db2.example", "app"), InlineData("資料庫", "Staging", "db.example", "app2")]
    public void 任一鍵值欄位不同就可以新增(string name, string env, string host, string account) =>
        Assert.Equal(2, With(Entry(), Entry(name, env, host, account)).Entries.Length);

    [Fact]
    public void 更新自己不算重複()
    {
        var data = With(Entry());
        var id = data.Entries[0].Id;
        var updated = data.Upsert(data.Entries[0] with { Password = "new" });
        Assert.Equal((id, "new"), (Assert.Single(updated.Entries).Id, updated.Entries[0].Password));
    }

    [Fact]
    public void 更新不存在的識別碼時拋錯() => Assert.Throws<VaultRuleException>(() => With().Upsert(Entry(id: "nope22")));

    [Theory, InlineData(" ", "Staging", "名稱"), InlineData("資料庫", "", "環境")]
    public void 必填欄位空白時拒絕(string name, string env, string field) =>
        Assert.Contains(field, Assert.Throws<VaultRuleException>(() => With(Entry(name, env))).Message);

    [Fact]
    public void 環境不在清單時拒絕() => Assert.Throws<VaultRuleException>(() => With(Entry(env: "UAT")));

    [Fact]
    public void 環境以清單上的寫法保存() => Assert.Equal("Staging", With(Entry(env: " staging")).Entries[0].Environment);

    [Fact]
    public void 環境改名會同步帳密()
    {
        var data = With(Entry(), Entry(env: "Dev")).UpsertEnvironment("Staging", new("UAT", "#000000", true));
        Assert.Equal(["UAT", "Dev"], data.Entries.Select(e => e.Environment));
        Assert.Equal(["PRD", "UAT", "Dev"], data.Environments.Select(e => e.Name));
    }

    [Fact]
    public void 環境名稱不能重複或空白()
    {
        Assert.Throws<VaultRuleException>(() => With().UpsertEnvironment(null, new("prd", "#000000", false)));
        Assert.Throws<VaultRuleException>(() => With().UpsertEnvironment("Dev", new("PRD", "#000000", false)));
        Assert.Throws<VaultRuleException>(() => With().UpsertEnvironment(null, new(" ", "#000000", false)));
    }

    [Fact]
    public void 使用中的環境不能刪除()
    {
        var data = With(Entry());
        Assert.Contains("1 筆", Assert.Throws<VaultRuleException>(() => data.RemoveEnvironment("Staging")).Message);
        Assert.Equal(["PRD", "Staging"], data.RemoveEnvironment("Dev").Environments.Select(e => e.Name));
    }

    [Fact]
    public void 刪除只移除指定的帳密()
    {
        var data = With(Entry(), Entry(name: "NP"));
        Assert.Equal("NP", Assert.Single(data.Remove(data.Entries[0].Id).Entries).Name);
    }

    [Fact]
    public void Json往返保留所有欄位與密碼前後空白()
    {
        var data = With(Entry(password: " p@ss\"\n ", description: "說明"));
        var back = VaultData.FromJson(data.ToJson());
        Assert.Equal(data.Entries[0], Assert.Single(back.Entries));
        Assert.Equal(data.Environments, back.Environments.AsEnumerable());
    }

    [Theory, InlineData("資料"), InlineData("DB.EX"), InlineData("app"), InlineData("報表用")]
    public void 搜尋比對名稱主機帳號說明(string text) => Assert.Single(With(Entry(description: "報表用"), Entry("NP", "Dev", "np", "x")).Search(text, null));

    [Fact]
    public void 搜尋不比對密碼() => Assert.Empty(With(Entry(password: "zzsecret")).Search("zzsecret", null));

    [Fact]
    public void 搜尋與環境同時套用()
    {
        var data = With(Entry(), Entry(env: "Dev"), Entry(name: "NP", env: "Dev"));
        Assert.Equal("Dev", Assert.Single(data.Search(" 資料庫 ", "Dev")).Environment);
        Assert.Equal(3, data.Search("", null).Count());
    }

    [Fact]
    public void ToString不含密碼()
    {
        var data = With(Entry(password: "zzsecret"));
        Assert.DoesNotContain("zzsecret", data.Entries[0].ToString() + data);
    }

    [Theory, InlineData("{}"), InlineData("null"), InlineData("""{"Entries":[]}"""), InlineData("""{"Entries":null,"Environments":[]}"""),
     InlineData("""{"Entries":[{"Id":"abc234"}],"Environments":[]}"""), InlineData("not json")]
    public void 內容不完整的Json會拋錯(string json) => Assert.Throws<VaultRuleException>(() => VaultData.FromJson(Encoding.UTF8.GetBytes(json)));
}
