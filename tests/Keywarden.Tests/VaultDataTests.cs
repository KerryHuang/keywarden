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
        Assert.Equal("NP", Assert.Single(data.Delete(data.Entries[0].Id, Now).Entries).Name);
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

    static CredentialEntry In(string category, string name = "資料庫", string env = "Staging") => Entry(name, env) with { Category = category };

    [Fact]
    public void 沒有類別的舊保管檔可以開啟()
    {
        var json = Encoding.UTF8.GetString(With(Entry()).ToJson()).Replace(",\"Category\":\"\"", "");
        Assert.DoesNotContain("Category", json);
        Assert.Equal("", VaultData.FromJson(Encoding.UTF8.GetBytes(json)).Entries[0].Category);
        var saved = With(In("資料庫"));
        Assert.Equal("資料庫", VaultData.FromJson(saved.ToJson()).Entries[0].Category);
    }

    [Fact]
    public void 類別只差大小寫時沿用既有寫法()
    {
        var data = With(In("SQL"), In(" sql ", "NP"));
        Assert.Equal(["SQL"], data.Categories);
        Assert.Equal("SQL", data.Entries[1].Category);
    }

    [Fact]
    public void 可以改掉唯一一筆的類別大小寫()
    {
        var data = With(In("sql"));
        Assert.Equal(["SQL"], data.Upsert(data.Entries[0] with { Category = "SQL" }).Categories);
    }

    [Fact]
    public void 類別清單不含空白與沒人用的()
    {
        var data = With(In("網站"), In("", "NP"), In("  ", "OL"));
        Assert.Equal(["網站"], data.Categories);
        Assert.Empty(data.Delete(data.Entries[0].Id, Now).Categories);
        var blank = data with { Entries = [data.Entries[0] with { Category = " " }] }; // 檔案裡已經是空白字元
        Assert.Empty(blank.Categories);
        Assert.Single(blank.Search("", null, ""));
    }

    [Fact]
    public void 搜尋環境與類別同時套用()
    {
        var data = With(In("SQL"), In("SQL", env: "Dev"), In("SQL", "NP", "Dev"), In("網站", "資料庫2", "Dev"), In("", "OL", "Dev"));
        Assert.Equal(("資料庫", "Dev"), data.Search("資料庫", "Dev", "sql").Select(e => (e.Name, e.Environment)).Single());
        Assert.Equal("OL", Assert.Single(data.Search("", null, "")).Name);
        Assert.Equal(3, data.Search("sql", null).Count());
    }

    static VaultData Deleted(params CredentialEntry[] entries) { var d = With(entries); return d.Delete(d.Entries[0].Id, Now); }

    [Fact]
    public void 刪除後查不到且可原樣復原()
    {
        var data = With(Entry() with { Category = "SQL" });
        var deleted = VaultData.FromJson(data.Delete(data.Entries[0].Id, Now).ToJson());
        Assert.Empty(deleted.Search("", null));
        Assert.Empty(deleted.Categories);
        Assert.Empty(deleted.HostsFor("資料庫", null).Hosts);
        var restored = deleted.Restore(data.Entries[0].Id, Now.AddDays(29));
        Assert.Equal(data.Entries[0], Assert.Single(restored.Entries));
        Assert.Empty(restored.Deleted);
    }

    [Fact]
    public void 滿30天後清除且不能復原()
    {
        var data = Deleted(Entry());
        var id = data.Deleted[0].Entry.Id;
        var before = Now.AddDays(30).AddSeconds(-1);
        Assert.Same(data, data.PurgeExpired(before));
        Assert.Single(data.Restore(id, before).Entries);
        Assert.Empty(data.PurgeExpired(Now.AddDays(30)).Deleted);
        Assert.Throws<VaultRuleException>(() => data.Restore(id, Now.AddDays(30)));
        Assert.Throws<VaultRuleException>(() => data.Purge(id).Restore(id, Now));
    }

    [Fact]
    public void 已有相同帳密時不能復原()
    {
        var data = Deleted(Entry()).Upsert(Entry(password: "new"));
        Assert.Throws<VaultRuleException>(() => data.Restore(data.Deleted[0].Entry.Id, Now));
        Assert.Single(data.Deleted);
    }

    [Fact]
    public void 環境改名或刪除後仍能復原()
    {
        var data = Deleted(Entry());
        var id = data.Deleted[0].Entry.Id;
        Assert.Equal("STG", data.UpsertEnvironment("Staging", new("STG", "#000000", false)).Restore(id, Now).Entries[0].Environment);
        var gone = VaultData.FromJson(data.RemoveEnvironment("Staging").ToJson()).Restore(id, Now);
        Assert.Equal(("Staging", true), (gone.Entries[0].Environment, gone.FindEnvironment("Staging")!.AlwaysAsk));
    }

    [Fact]
    public void 舊保管檔沒有最近刪除欄位仍可開啟()
    {
        var json = System.Text.Json.Nodes.JsonNode.Parse(With(Entry()).ToJson())!.AsObject();
        Assert.True(json.Remove("Deleted"));
        Assert.Empty(VaultData.FromJson(Encoding.UTF8.GetBytes(json.ToJsonString())).Deleted);
    }

    [Fact]
    public void 主機只有一個就帶入否則看環境()
    {
        var one = With(Entry("DB", "PRD", "a"), Entry("DB", "Dev", "A", "other"), Entry("DB", "Staging", ""));
        Assert.Equal("a", one.HostsFor(" db ", null).Pick);
        Assert.Equal("a", one.HostsFor("db", "Staging").Pick);
        var two = one.Upsert(Entry("DB", "Staging", "b"));
        Assert.Equal((null, "b", null), (two.HostsFor("DB", null).Pick, two.HostsFor("DB", "Staging").Pick, two.HostsFor("D", null).Pick));
        Assert.Equal(["a", "b"], two.HostsFor("DB", null).Hosts);
        var many = two.Upsert(Entry("DB", "Staging", "c"));
        Assert.Null(many.HostsFor("DB", "Staging").Pick);
        Assert.Empty(many.HostsFor("", null).Hosts);
    }

    [Fact]
    public void 產生的密碼符合規則且不重複()
    {
        var all = Enumerable.Range(0, 2000).Select(_ => PasswordGenerator.Create()).ToList();
        Assert.Equal(2000, all.Distinct().Count());
        Assert.All(all, p => Assert.Matches(@"^(?=.*[A-Z])(?=.*[a-z])(?=.*[2-9])(?=.*[-_.])(?!.*[0O1lI])[A-Za-z0-9][-A-Za-z0-9_.]{18}[A-Za-z0-9]$", p));
    }

    [Fact]
    public void 環境換大小寫重建後改名仍跟著改()
    {
        var data = Deleted(Entry());
        data = data.RemoveEnvironment("Staging").UpsertEnvironment(null, new("staging", "#000000", false)).UpsertEnvironment("staging", new("UAT", "#000000", false));
        var restored = data.Restore(data.Deleted[0].Entry.Id, Now);
        Assert.Equal("UAT", restored.Entries[0].Environment);
        Assert.Null(restored.FindEnvironment("Staging"));
    }

    [Fact]
    public void 只有空白的主機不列入建議() => Assert.Equal("a", With(Entry("DB", "PRD", "  "), Entry("DB", "Dev", "a")).HostsFor("DB", null).Pick);
}
