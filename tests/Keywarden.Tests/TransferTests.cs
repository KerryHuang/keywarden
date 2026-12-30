using System.Text;
using Keywarden.Core.Transfer;
using Keywarden.Core.Vault;

namespace Keywarden.Tests;

public sealed class TransferTests
{
    const string Password = "fixture password 1";
    static readonly DateTimeOffset Now = new(2026, 12, 29, 9, 0, 0, TimeSpan.Zero);
    static readonly Dictionary<int, ConflictChoice> NoChoices = [];

    static CredentialEntry Entry(string name = "資料庫", string env = "Dev", string password = "p@ss", string host = "db.example") =>
        new("", name, env, host, "app", password, "說明", Now) { Category = "SQL" };

    static VaultData With(params CredentialEntry[] entries) => entries.Aggregate(VaultData.CreateDefault(), (d, e) => d.Upsert(e));
    static ImportSource Csv(string text) => CsvTransfer.Read(Encoding.UTF8.GetBytes(text));
    static object[] Fields(CredentialEntry e) => [e.Name, e.Environment, e.Host, e.Account, e.Password, e.Description, e.Category];

    [Fact]
    public void 加密匯出往返所有欄位一致()
    {
        var data = With(Entry(password: " a,\"b\"\n中文 "));
        var file = EncryptedExport.Write(data, Password, new(8192, 1));
        Assert.Equal(-1, file.AsSpan().IndexOf("db.example"u8));
        var source = EncryptedExport.Read(file, Password);
        Assert.Equal(Fields(data.Entries[0]), Fields(Assert.Single(source.Rows).Entry));
        Assert.Equal(["PRD", "Staging", "Dev"], source.Environments.Select(e => e.Name));
    }

    [Fact]
    public void 加密匯出的密碼至少12字元() => Assert.Throws<VaultRuleException>(() => EncryptedExport.Write(With(), "short", new(8192, 1)));

    [Fact]
    public void 可開啟Windows產生的固定檔()
    {
        var file = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "export-win.kwx"));
        Assert.Equal(["資料庫", "PRD", "db.example", "app_rw", "p@ss,\"字\" ", "第一行\n第二行", ""], Fields(Assert.Single(EncryptedExport.Read(file, Password).Rows).Entry));
    }

    [Theory, InlineData("a,b"), InlineData("say \"hi\""), InlineData("第一行\n第二行"), InlineData("=1+1"), InlineData(" 前後空白 "), InlineData("a\r\nb"), InlineData("")]
    public void CSV往返一致(string password)
    {
        var data = With(Entry(password: password));
        Assert.Equal(Fields(data.Entries[0]), Fields(Assert.Single(CsvTransfer.Read(CsvTransfer.Write(data)).Rows).Entry));
    }

    [Fact]
    public void CSV標題與編碼()
    {
        var file = CsvTransfer.Write(With());
        Assert.Equal([0xEF, 0xBB, 0xBF], file[..3]);
        Assert.Equal("名稱,環境,主機,帳號,密碼,說明,類別", Encoding.UTF8.GetString(file[3..]).Trim());
    }

    [Fact]
    public void CSV欄位順序可以不同() => Assert.Equal(["DB", "Dev", "h", "a", "p", "d", "c"], Fields(Assert.Single(Csv("密碼,類別,說明,名稱,環境,主機,帳號\np,c,d,DB,Dev,h,a\n").Rows).Entry));

    [Fact]
    public void 非UTF8的CSV拒絕()
    {
        byte[] big5 = [0xA6, 0x57, 0xBA, 0xD9, 0x2C, 0xC0, 0xF4, 0xB9, 0xD2]; // Big5 的「名稱,環境」
        Assert.Contains("請另存為 UTF-8", Assert.Throws<ImportFormatException>(() => CsvTransfer.Read(big5)).Message);
    }

    [Theory, InlineData(""), InlineData("名稱,環境,主機\nDB,Dev,h\n")]
    public void CSV缺少必要標題時拒絕(string text)
    {
        var message = Assert.Throws<ImportFormatException>(() => Csv(text)).Message;
        Assert.Contains("帳號、密碼、說明", message);
    }

    [Theory, InlineData("名稱,環境,主機,帳號,密碼,說明\nDB,Dev,h\n"), InlineData("名稱,環境,主機,帳號,密碼,說明\nDB,Dev,h,a,p,d,多的\n"), InlineData("名稱,環境,主機,帳號,密碼,說明\nDB,Dev,h,a,\"p\"x,d\n")]
    public void CSV資料列格式錯誤時拒絕並指出列號(string text) => Assert.Contains("第 2 列", Assert.Throws<ImportFormatException>(() => Csv(text)).Message);

    [Fact]
    public void 預覽分出新增重複與錯誤()
    {
        var plan = ImportPlan.Build(With(Entry("DB", host: "h")), Csv("名稱,環境,主機,帳號,密碼,說明\ndb,dev,h,app,p2,\nNP,Dev,h,a,p,\n,Dev,h,a,p,\nnp,DEV,H,A,p,\n"));
        Assert.Equal("NP", Assert.Single(plan.New).Entry.Name);
        Assert.Equal((2, "DB"), (Assert.Single(plan.Conflicts).Incoming.Line, plan.Conflicts[0].Existing.Name));
        Assert.Equal(2, plan.Errors.Length);
        Assert.Contains("第 4 列", plan.Errors[0]);
        Assert.Matches("第 5 列.*第 3 列", plan.Errors[1]);
    }

    [Fact]
    public void 沒見過的環境一律每次都要核准()
    {
        var incoming = With().UpsertEnvironment(null, new("UAT", "#123456", false)).Upsert(Entry(env: "UAT"));
        var plan = ImportPlan.Build(With(), EncryptedExport.Read(EncryptedExport.Write(incoming, Password, new(8192, 1)), Password));
        Assert.Equal(new EnvironmentDef("UAT", "#123456", true), Assert.Single(plan.NewEnvironments));
        var fromCsv = ImportPlan.Build(With(), Csv("名稱,環境,主機,帳號,密碼,說明\nDB,SIT,h,a,p,\nDB,sit,h2,a,p,\n"));
        Assert.Equal(("SIT", true), (Assert.Single(fromCsv.NewEnvironments).Name, fromCsv.NewEnvironments[0].AlwaysAsk));
        Assert.Equal(["SIT", "SIT"], fromCsv.Apply(With(), NoChoices).Entries.Select(e => e.Environment));
    }

    [Fact]
    public void 已存在的環境保留本機設定()
    {
        var incoming = With().UpsertEnvironment("PRD", new("PRD", "#000000", false)).Upsert(Entry(env: "PRD"));
        var source = EncryptedExport.Read(EncryptedExport.Write(incoming, Password, new(8192, 1)), Password);
        var result = ImportPlan.Build(With(), source).Apply(With(), NoChoices);
        Assert.Equal(new EnvironmentDef("PRD", "#D13438", true), result.FindEnvironment("PRD"));
        Assert.Single(result.Entries);
    }

    [Theory, InlineData(ConflictChoice.Skip, "p@ss"), InlineData(ConflictChoice.Overwrite, "p2")]
    public void 略過與覆蓋依選擇套用(ConflictChoice choice, string expected)
    {
        var current = With(Entry());
        var plan = ImportPlan.Build(current, Csv("名稱,環境,主機,帳號,密碼,說明\n資料庫,Dev,db.example,app,p2,\n"));
        var result = plan.Apply(current, new Dictionary<int, ConflictChoice> { [2] = choice });
        Assert.Equal((current.Entries[0].Id, expected), (Assert.Single(result.Entries).Id, result.Entries[0].Password));
    }

    [Fact]
    public void 有衝突沒選擇時拋錯()
    {
        var current = With(Entry());
        var plan = ImportPlan.Build(current, Csv("名稱,環境,主機,帳號,密碼,說明\n資料庫,Dev,db.example,app,p2,\n"));
        Assert.Throws<InvalidOperationException>(() => plan.Apply(current, NoChoices));
    }

    [Theory, InlineData("名稱,環境,主機,帳號,密碼,說明\nDB,Dev,h,a,p,d\n"), InlineData("Name,Environment,Host,Account,Password,Description\nDB,Dev,h,a,p,d\n")]
    public void 沒有類別欄的舊CSV可以匯入(string text) => Assert.Equal(["DB", "Dev", "h", "a", "p", "d", ""], Fields(Assert.Single(Csv(text).Rows).Entry));

    [Theory, InlineData("名稱,環境,主機,帳號,密碼,說明\n資料庫,Dev,db.example,app,p2,\n", "SQL"),
     InlineData("名稱,環境,主機,帳號,密碼,說明,類別\n資料庫,Dev,db.example,app,p2,, \n", "SQL"),
     InlineData("名稱,環境,主機,帳號,密碼,說明,類別\n資料庫,Dev,db.example,app,p2,,網站\n", "網站")]
    public void 覆蓋時空白類別保留原值(string text, string expected)
    {
        var current = With(Entry());
        var result = ImportPlan.Build(current, Csv(text)).Apply(current, new Dictionary<int, ConflictChoice> { [2] = ConflictChoice.Overwrite });
        Assert.Equal(("p2", expected), (Assert.Single(result.Entries).Password, result.Entries[0].Category));
    }

    [Fact]
    public void 匯出不含最近刪除()
    {
        var data = With(Entry());
        data = data.Delete(data.Entries[0].Id, Now);
        var opened = Keywarden.Core.Vault.SealedFile.OpenWithPassword(FileKind.Export, EncryptedExport.Write(data, Password, new(8192, 1)), Password);
        Assert.Equal(-1, opened.Plain.AsSpan().IndexOf("db.example"u8));
        Assert.Empty(CsvTransfer.Read(CsvTransfer.Write(data)).Rows);
    }
}
