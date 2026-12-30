using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Keywarden.App.Broker;
using Keywarden.Core;
using Keywarden.Core.Broker;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Keywarden.Tests;

/// <summary>啟動真實的 kw 程序，經真實 pipe 連到處理程式；只有核准者是假的。</summary>
public sealed class CliEndToEndTests : IAsyncLifetime
{
    static readonly string Kw = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "kw.exe" : "kw");
    static CancellationToken Ct => TestContext.Current.CancellationToken;
    readonly VaultFixture _f = new();
    readonly FakeApprover _approver = new() { Answer = ApprovalAnswer.Once };
    PipeServer? _server;

    string Home => _f.Dir["home"];

    public async ValueTask InitializeAsync()
    {
        _f.CreateFile(_f.Entry("DB", account: "zzaccount", description: "測試庫"), _f.Entry("DB", "PRD", account: "zzaccount"));
        await _f.Vault.UnlockAsync(VaultFixture.Password);
    }

    public async ValueTask DisposeAsync()
    {
        if (_server is not null) await _server.DisposeAsync();
        _f.Dispose();
    }

    void Serve() => (_server = new(Wire.PipeName(Home), new BrokerService(_f.Vault, _approver, _f.Time).HandleAsync)).Start();

    Process Start(params string[] args)
    {
        var info = new ProcessStartInfo(Kw, args) { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, WorkingDirectory = _f.Dir.Root, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        info.Environment["KEYWARDEN_HOME"] = Home;
        return Process.Start(info)!;
    }

    async Task<(int Code, string Out, string Err)> Run(params string[] args)
    {
        using var p = Start(args);
        var (o, e) = (p.StandardOutput.ReadToEndAsync(Ct), p.StandardError.ReadToEndAsync(Ct));
        await p.WaitForExitAsync(Ct).WaitAsync(TimeSpan.FromSeconds(20), Ct);
        return (p.ExitCode, await o, await e);
    }

    // 比對完整的值：隨機產生的識別碼也可能剛好有 zz
    static void AssertNoSecret(string text) { Assert.DoesNotContain("zzaccount", text); Assert.DoesNotContain("zzsecret", text); }

    [Fact]
    public async Task App未執行時exit120()
    {
        var (code, output, error) = await Run("list");
        Assert.Equal((120, ""), (code, output));
        Assert.Contains("沒有執行", error);
    }

    [Fact]
    public async Task 英文設定時kw的訊息是英文()
    {
        _f.Settings.Save(new(Language: Language.English));
        Assert.Contains("keywarden is not running", (await Run("list")).Err);
        var (_, usage, _) = await Run("--help");
        Assert.Contains("Usage:", usage);
        Assert.DoesNotMatch(Sources.Chinese(), usage);
    }

    [Fact]
    public async Task 用法錯誤時exit2且說明在stderr()
    {
        var (code, output, error) = await Run("run", "DB/Staging", "tool");
        Assert.Equal((2, ""), (code, output));
        Assert.Contains("kw run", error);
        (code, output, _) = await Run("--help");
        Assert.Equal(0, code);
        Assert.Contains("kw list", output);
    }

    [Fact]
    public async Task list列出識別碼但不含帳號密碼()
    {
        Serve();
        var entry = _f.Vault.Data!.Entries.Single(e => e.Environment == "Staging");
        _f.Vault.Save(_f.Vault.Data!.Upsert(entry with { Category = "SQL" }));
        var (code, output, _) = await Run("list", "--env", "Staging");
        Assert.Equal(0, code);
        // 類別只能加在最後，既有腳本會依位置取前四欄
        Assert.Equal(["識別碼\t名稱/環境\t主機\t說明\t類別", $"{entry.Id}\t{entry.Name}/Staging\t{entry.Host}\t{entry.Description}\tSQL"], output.TrimEnd().ReplaceLineEndings("\n").Split('\n'));
        Assert.Contains(_f.Vault.Data!.Entries[0].Id, output);
        Assert.Contains("測試庫", output);
        Assert.DoesNotContain("PRD", output);
        AssertNoSecret(output);
        _f.Vault.Lock();
        Assert.Equal(121, (await Run("list")).Code);
    }

    [Fact]
    public async Task 輸出與結束碼原樣傳回()
    {
        Serve();
        Assert.Equal((0, "a [REDACTED] b", "err [REDACTED]"), await Run("run", "DB/Staging", "--", CommandRunnerTests.Tool, "secret"));
        Assert.Equal((7, "", ""), await Run("run", "DB/Staging", "--", CommandRunnerTests.Tool, "exit", "7"));
        Assert.Equal((0, "[\"a b\",\"\",\"--\",\"--set\"]", ""), await Run("run", "DB/Staging", "--", CommandRunnerTests.Tool, "args", "a b", "", "--", "--set"));
        Assert.Equal(_f.Dir.Root, _approver.Asked[0].Use.WorkingDirectory, ignoreCase: true);
    }

    [Theory, InlineData(ApprovalAnswer.Deny, 122), InlineData(ApprovalAnswer.TimedOut, 123)]
    public async Task 拒絕與逾時的結束碼(ApprovalAnswer answer, int expected)
    {
        Serve();
        _approver.Answer = answer;
        var (code, output, error) = await Run("run", "DB/Staging", "--", CommandRunnerTests.Tool, "exit", "0");
        Assert.Equal((expected, ""), (code, output));
        Assert.StartsWith("kw: ", error);
    }

    [Fact]
    public async Task 找不到帳密與程式的結束碼()
    {
        Serve();
        Assert.Equal(124, (await Run("run", "none/Dev", "--", CommandRunnerTests.Tool)).Code);
        Assert.Equal(125, (await Run("run", "DB/Staging", "--", "no-such-tool")).Code);
    }

    [Fact]
    public async Task kw被結束時目標程式也結束()
    {
        Serve();
        using var p = Start("run", "DB/Staging", "--", CommandRunnerTests.Tool, "tree", _f.Dir["pids"]);
        for (var i = 0; i < 500 && !(File.Exists(_f.Dir["pids"]) && new FileInfo(_f.Dir["pids"]).Length > 0); i++) await Task.Delay(20, Ct);
        await Task.Delay(50, Ct);
        var pids = File.ReadAllText(_f.Dir["pids"]).Split(' ').Select(int.Parse).ToList();
        p.Kill();
        for (var i = 0; i < 100 && Process.GetProcesses().Any(x => pids.Contains(x.Id)); i++) await Task.Delay(50, Ct);
        Assert.DoesNotContain(Process.GetProcesses(), x => pids.Contains(x.Id));
    }

    async Task<McpClient> Mcp() => await McpClient.CreateAsync(new StdioClientTransport(new()
    {
        Command = Kw, Arguments = ["mcp"], WorkingDirectory = _f.Dir.Root, EnvironmentVariables = new Dictionary<string, string?> { ["KEYWARDEN_HOME"] = Home },
    }), new() { ClientInfo = new() { Name = "測試用戶端", Version = "1" } }, cancellationToken: Ct);

    static string Text(CallToolResult r) => string.Join("\n", r.Content.OfType<TextContentBlock>().Select(c => c.Text));

    [Fact]
    public async Task MCP列出兩個工具且查詢不含帳號()
    {
        Serve();
        await using var client = await Mcp();
        Assert.Equal(["list_credentials", "run_with_credential"], (await client.ListToolsAsync(cancellationToken: Ct)).Select(t => t.Name).Order());
        Assert.All(await client.ListToolsAsync(cancellationToken: Ct), t => Assert.DoesNotMatch(Sources.Chinese(), t.Description + t.JsonSchema));
        var result = await client.CallToolAsync("list_credentials", cancellationToken: Ct);
        Assert.NotEqual(true, result.IsError);
        Assert.Contains("測試庫", Text(result));
        AssertNoSecret(Text(result));
    }

    [Fact]
    public async Task MCP執行回傳結束碼與遮蔽後輸出()
    {
        Serve();
        await using var client = await Mcp();
        var result = await client.CallToolAsync("run_with_credential", new Dictionary<string, object?> { ["credential"] = "DB/Staging", ["executable"] = CommandRunnerTests.Tool, ["arguments"] = new[] { "secret" } }, cancellationToken: Ct);
        Assert.NotEqual(true, result.IsError);
        Assert.Contains("結束碼 0", Text(result));
        Assert.Contains("a [REDACTED] b", Text(result));
        Assert.Contains("err [REDACTED]", Text(result));
        Assert.Contains("測試用戶端", _approver.Asked[0].Source);
        _approver.Answer = ApprovalAnswer.Deny;
        result = await client.CallToolAsync("run_with_credential", new Dictionary<string, object?> { ["credential"] = "DB/Staging", ["executable"] = CommandRunnerTests.Tool, ["variables"] = new Dictionary<string, string> { ["P"] = "password" } }, cancellationToken: Ct);
        Assert.True(result.IsError);
        Assert.Contains("拒絕", Text(result));
        Assert.Equal(["P"], _approver.Asked[1].Use.Variables.Keys);
    }

    [Fact]
    public async Task MCP輸出超過100KB時截斷並註明()
    {
        Serve();
        await using var client = await Mcp();
        var result = await client.CallToolAsync("run_with_credential", new Dictionary<string, object?> { ["credential"] = "DB/Staging", ["executable"] = CommandRunnerTests.Tool, ["arguments"] = new[] { "flood", "300000" } }, cancellationToken: Ct);
        Assert.Contains("截斷", Text(result));
        Assert.InRange(Text(result).Length, 100_000, 103_000);
    }
}
