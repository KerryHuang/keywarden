using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Keywarden.Core;
using Keywarden.Core.Transfer;
using Keywarden.Core.Vault;

namespace Keywarden.Tests;

/// <summary>語言是整個程式共用的狀態，會切換它的測試不能與其他測試同時跑。</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LanguageCollection { public const string Name = "language"; }

[Collection(LanguageCollection.Name)]
public sealed partial class LangTests : IDisposable
{
    static readonly CultureInfo Taiwan = new("zh-TW");
    public void Dispose() => Lang.Use(Language.Chinese, Taiwan);

    [Fact]
    public void 中文原樣英文查表並套用參數()
    {
        Lang.Use(Language.Chinese, new("en-US"));
        Assert.Equal("沒有「UAT」這個環境", Lang.T("沒有「{0}」這個環境", "UAT"));
        Lang.Use(Language.English, Taiwan);
        Assert.Equal("There is no environment named “UAT”", Lang.T("沒有「{0}」這個環境", "UAT"));
        Assert.Equal("沒有這個鍵 1", Lang.T("沒有這個鍵 {0}", 1));
        Assert.Equal(", ", Lang.T("、"));
    }

    [Theory, InlineData("zh-TW", false), InlineData("zh-CN", false), InlineData("en-US", true), InlineData("ja-JP", true)]
    public void 系統語言決定預設(string system, bool english)
    {
        Lang.Use(Language.System, new(system));
        Assert.Equal(english, Lang.IsEnglish);
    }

    [Fact]
    public void 每個T的鍵都有英文且參數編號相同()
    {
        var keys = Sources.Files().SelectMany(Sources.Keys).ToHashSet();
        Assert.NotEmpty(keys);
        var english = XDocument.Load(Path.Combine(Sources.Root, "src", "Keywarden.Core", "Text", "English.resx")).Root!.Elements("data")
            .ToDictionary(d => d.Attribute("name")!.Value, d => d.Element("value")!.Value);
        Assert.Empty(keys.Except(english.Keys));
        Assert.Empty(english.Keys.Except(keys));
        static string[] Slots(string s) => [.. Placeholder().Matches(s).Select(m => m.Value).Distinct().Order()];
        Assert.DoesNotContain(english, e => !Slots(e.Key).SequenceEqual(Slots(e.Value)));
        Assert.DoesNotContain(english, e => Sources.Chinese().IsMatch(e.Value));
    }

    [Fact]
    public void 原始碼沒有漏翻的中文() => Assert.Empty(Sources.Files().SelectMany(Sources.Untranslated));

    [GeneratedRegex(@"\{\d+")] private static partial Regex Placeholder();

    [Fact]
    public void 環境名稱只在中文介面換顯示()
    {
        string[] all = ["PRD", "Staging", "Dev", "UAT"];
        Assert.Equal(["正式", "測試", "開發", "UAT"], all.Select(n => EnvironmentNames.Display(n, all)));
        Assert.Equal(["正式（PRD）", "UAT"], new[] { "PRD", "UAT" }.Select(n => EnvironmentNames.Full(n, all)));
        Lang.Use(Language.English, Taiwan);
        Assert.Equal(all, all.Select(n => EnvironmentNames.Display(n, all)));
        Assert.Equal(all, all.Select(n => EnvironmentNames.Full(n, all)));
    }

    [Fact]
    public void 自訂名稱與預設顯示相同時顯示原名()
    {
        string[] all = ["PRD", "正式", "Dev"];
        Assert.Equal(["PRD", "正式", "開發"], all.Select(n => EnvironmentNames.Display(n, all)));
        Assert.Equal("PRD", EnvironmentNames.Full("PRD", all));
    }

    [Fact]
    public void CSV匯出跟著語言且兩種標題都能匯入()
    {
        var data = VaultData.CreateDefault().Upsert(new("", "DB", "Dev", "h", "a", "p", "d", default));
        var chinese = CsvTransfer.Write(data);
        Lang.Use(Language.English, Taiwan);
        var english = CsvTransfer.Write(data);
        Assert.StartsWith("Name,Environment,Host,Account,Password,Description,Category\r\n", Encoding.UTF8.GetString(english[3..]));
        foreach (var file in new[] { chinese, english })
        {
            var e = Assert.Single(CsvTransfer.Read(file).Rows).Entry;
            Assert.Equal(("DB", "Dev", "h", "a", "p", "d"), (e.Name, e.Environment, e.Host, e.Account, e.Password, e.Description));
        }
        Lang.Use(Language.Chinese, Taiwan);
        var mixed = Assert.Throws<ImportFormatException>(() => CsvTransfer.Read(Encoding.UTF8.GetBytes("Name,Environment,Host,Account,密碼,說明\nDB,Dev,h,a,p,d\n")));
        Assert.Contains("Password、Description", mixed.Message);
        // 只有類別用另一種語言時，不能當成沒有類別而默默漏掉
        foreach (var (header, row) in new[] { ("名稱,環境,主機,帳號,密碼,說明,Category", "SQL"), ("Name,Environment,Host,Account,Password,Description,類別", "SQL"), ("名稱,環境,主機,帳號,密碼,說明,類別,Category", ",SQL") })
            Assert.Contains("混用", Assert.Throws<ImportFormatException>(() => CsvTransfer.Read(Encoding.UTF8.GetBytes(header + "\nDB,Dev,h,a,p,d," + row + "\n"))).Message);
    }

    [Fact]
    public void 不認得的外觀與語言回預設但保留其他設定()
    {
        using var dir = new TempDir();
        var path = dir.Write("settings.json", """{"RememberComputer":true,"AutoLockMinutes":30,"Theme":"Sepia","Language":7}""");
        Assert.Equal(new Settings(true, 30), new SettingsStore(path).Current);
        new SettingsStore(path).Save(new(true, 30, Theme.Dark, Language.English));
        Assert.Contains("\"Dark\"", File.ReadAllText(path));
        Assert.Equal(new Settings(true, 30, Theme.Dark, Language.English), new SettingsStore(path).Current);
    }

    [Fact]
    public void 備份位置與停用的金鑰會保存且舊設定檔讀得到()
    {
        using var dir = new TempDir();
        var path = dir.Write("settings.json", """{"RememberComputer":true,"AutoLockMinutes":30}""");
        Assert.Empty(new SettingsStore(path).Current.BackupFolders);
        new SettingsStore(path).Save(new(BackupFolders: ["/a", "/b"], RetiredKeys: ["0A"]));
        var read = new SettingsStore(path).Current;
        Assert.Equal(["/a", "/b"], read.BackupFolders);
        Assert.Equal(["0A"], read.RetiredKeys);
        dir.Write("settings.json", """{"BackupFolders":[null,"","/c"]}""");
        Assert.Equal(["/c"], new SettingsStore(path).Current.BackupFolders);
    }
}

/// <summary>掃描原始碼裡的翻譯鍵與漏翻的中文。</summary>
static partial class Sources
{
    public static string Root { get; } = Find(AppContext.BaseDirectory);

    static string Find(string from) => File.Exists(Path.Combine(from, "Keywarden.slnx")) ? from : Find(Path.GetDirectoryName(from) ?? throw new DirectoryNotFoundException("找不到 repo 根目錄"));

    // 這些檔案本身就是中英對照或固定的檔案格式
    static readonly string[] Allowed = ["Lang.cs", "EnvironmentNames.cs"];

    public static IEnumerable<string> Files() => Directory.EnumerateFiles(Path.Combine(Root, "src"), "*", SearchOption.AllDirectories)
        .Where(f => Path.GetExtension(f) is ".cs" or ".axaml" && !f.Split(Path.DirectorySeparatorChar).Any(p => p is "bin" or "obj") && !Allowed.Contains(Path.GetFileName(f)));

    /// <summary>去掉註解；字串先比對，內容裡的 // 才不會被當成註解。</summary>
    static string Code(string file) => file.EndsWith(".cs")
        ? Token().Replace(File.ReadAllText(file), m => m.Value.StartsWith("//") || m.Value.StartsWith("/*") ? "" : m.Value)
        : XmlComment().Replace(File.ReadAllText(file), "");

    static Regex Call(string file) => file.EndsWith(".cs") ? CodeKey() : XamlKey();

    public static IEnumerable<string> Keys(string file) => Call(file).Matches(Code(file)).Select(m => file.EndsWith(".cs") ? Regex.Unescape(m.Groups[1].Value) : m.Groups[1].Value);

    public static IEnumerable<string> Untranslated(string file) =>
        Call(file).Replace(Code(file), "").Split('\n').Where(l => Chinese().IsMatch(l) && !(l.Contains("ChineseHeaders =") || l.Contains("Content=\"中文\"")) || (file.EndsWith(".cs") && DynamicKey().IsMatch(l)))
            .Select(l => $"{Path.GetFileName(file)}: {l.Trim()}");

    [GeneratedRegex("""
        "{3}[\s\S]*?"{3}|@\$?"(?:""|[^"])*"|"(?:\\.|[^"\\\n])*"|'(?:\\.[^']*|[^'\\\n])'|//[^\n]*|/\*[\s\S]*?\*/
        """)]
    private static partial Regex Token();
    [GeneratedRegex(@"<!--[\s\S]*?-->")] private static partial Regex XmlComment();
    [GeneratedRegex("""\bT\("((?:\\.|[^"\\])*)"(?=[,)])""")] private static partial Regex CodeKey();
    [GeneratedRegex(@"\{l:T '([^']*)'\}")] private static partial Regex XamlKey();
    /// <summary>鍵必須直接寫在呼叫裡，掃描才找得到。</summary>
    [GeneratedRegex("""(?<![\w.>)])T\((?!")""")] private static partial Regex DynamicKey();
    [GeneratedRegex(@"[\u3000-\u303F\u4E00-\u9FFF\uFF00-\uFFEF]")] public static partial Regex Chinese();
}
