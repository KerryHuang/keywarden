using System.Collections;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Keywarden.App.Broker;
using Keywarden.Core.Broker;
using Keywarden.Core.Vault;

namespace Keywarden.Tests;

public sealed class CommandRunnerTests : IDisposable
{
    internal static readonly string Tool = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "FakeTool.exe" : "FakeTool");
    internal static readonly Dictionary<string, string> Env = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
    static readonly Dictionary<string, string> Defaults = new() { ["KW_HOST"] = "host", ["KW_ACCOUNT"] = "account", ["KW_PASSWORD"] = "password" };

    readonly TempDir _dir = new();
    readonly MemoryStream _out = new(), _err = new();
    static CancellationToken Ct => TestContext.Current.CancellationToken;
    public void Dispose() => _dir.Dispose();

    string Out => Encoding.UTF8.GetString(_out.ToArray());
    string Err => Encoding.UTF8.GetString(_err.ToArray());

    UseRequest Request(string executable, string[] args, Dictionary<string, string>? variables = null) =>
        UseRequest.For(new("abc234", "DB", "Dev", "db.example", "app", "", "", default), executable, args, _dir.Root, variables ?? Defaults);

    Task Collect(bool error, byte[] data) { lock (_out) (error ? _err : _out).Write(data); return Task.CompletedTask; }

    Task<int> Run(string[] args, Dictionary<string, string>? env = null, Dictionary<string, string>? variables = null, CancellationToken? cancel = null, string? exe = null) =>
        CommandRunner.RunAsync(Request(exe ?? Tool, args, variables), "zzsecret", env ?? Env, Collect, cancel ?? Ct);

    string Script(string name, string content = "@echo %*\r\n")
    {
        var path = _dir.Write(name, content);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    [Fact]
    public void 從呼叫端的PATH找到執行檔()
    {
        var env = new Dictionary<string, string> { ["PATH"] = string.Join(Path.PathSeparator, _dir["none"], AppContext.BaseDirectory) };
        Assert.Equal(Tool, CommandRunner.Resolve("FakeTool", _dir.Root, env), ignoreCase: true);
    }

    [Fact]
    public void 工作目錄裡的同名檔不會被當成PATH上的程式()
    {
        Script(OperatingSystem.IsWindows() ? "FakeTool.cmd" : "FakeTool");
        Assert.Throws<CommandException>(() => CommandRunner.Resolve("FakeTool", _dir.Root, new Dictionary<string, string> { ["PATH"] = "" }));
    }

    [Fact]
    public void 含路徑時以工作目錄解析()
    {
        var path = Script(OperatingSystem.IsWindows() ? "sub/tool.cmd" : "sub/tool");
        Assert.Equal(Path.GetFullPath(path), CommandRunner.Resolve("./sub/tool", _dir.Root, Env), ignoreCase: true);
        Assert.Equal(Path.GetFullPath(path), CommandRunner.Resolve(path, _dir.Root, Env), ignoreCase: true);
    }

    [Theory, InlineData("no-such-tool"), InlineData("./no-such-tool"), InlineData(""), InlineData("a\0b")]
    public void 找不到時拋錯(string name) => Assert.Throws<CommandException>(() => CommandRunner.Resolve(name, _dir.Root, Env));

    [Fact]
    public async Task 只放入指定變數且沿用呼叫端環境()
    {
        var env = new Dictionary<string, string>(Env) { ["FROM_CALLER"] = "yes" };
        Assert.Equal(0, await Run(["env", "DB_USER", "KW_PASSWORD", "FROM_CALLER", "KW_HOST"], env, new() { ["DB_USER"] = "account" }));
        var result = JsonSerializer.Deserialize<Dictionary<string, string?>>(Out)!;
        Assert.Equal(("app", null, "yes", null), (result["DB_USER"], result["KW_PASSWORD"], result["FROM_CALLER"], result["KW_HOST"]));
    }

    [Fact]
    public async Task 呼叫端沒給的變數不會帶入App自己的環境()
    {
        Environment.SetEnvironmentVariable("ONLY_IN_APP", "x");
        await Run(["env", "ONLY_IN_APP"]);
        Assert.Null(JsonSerializer.Deserialize<Dictionary<string, string?>>(Out)!["ONLY_IN_APP"]);
    }

    [Fact]
    public async Task 欄位名稱不對時拒絕() =>
        await Assert.ThrowsAsync<CommandException>(() => Run(["exit", "0"], variables: new() { ["X"] = "secret" }));

    [Fact]
    public async Task 參數原樣傳遞()
    {
        string[] args = ["a b", "q\"uote", "中文", "", @"tail\", "%PATH%", "a&b"];
        await Run(["args", .. args]);
        Assert.Equal(args, JsonSerializer.Deserialize<string[]>(Out));
    }

    [Fact]
    public async Task 結束碼與工作目錄()
    {
        Assert.Equal(7, await Run(["exit", "7"]));
        await Run(["cwd"]);
        Assert.Equal(Path.GetFileName(_dir.Root), Path.GetFileName(Out));
    }

    [Fact]
    public async Task 輸出中的密碼已遮蔽()
    {
        await Run(["secret"]);
        Assert.Equal(("a [REDACTED] b", "err [REDACTED]"), (Out, Err));
    }

    [Fact]
    public async Task 大量輸出不遺失() { await Run(["flood", "3000000"]); Assert.Equal(3_000_000, _out.Length); }

    [Fact]
    public async Task 標準輸入立即結束() { await Run(["stdin"]); Assert.Equal("0", Out); }

    [Fact]
    public async Task 取消時結束整組程序()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var run = Run(["tree", _dir["pids"]], cancel: stop.Token);
        while (!File.Exists(_dir["pids"]) || new FileInfo(_dir["pids"]).Length == 0) await Task.Delay(20, Ct);
        await Task.Delay(50, Ct);
        var pids = File.ReadAllText(_dir["pids"]).Split(' ').Select(int.Parse).ToList();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        // 電腦忙的時候程序要多一點時間才會消失
        for (var i = 0; i < 50 && Process.GetProcesses().Any(p => pids.Contains(p.Id)); i++) await Task.Delay(100, Ct);
        Assert.DoesNotContain(Process.GetProcesses(), p => pids.Contains(p.Id));
    }

    [Fact]
    public async Task 輸出送不出去時結束程序()
    {
        var run = CommandRunner.RunAsync(Request(Tool, ["secret"]), "zzsecret", Env, (_, _) => throw new IOException("斷線"), Ct);
        await Assert.ThrowsAsync<IOException>(() => run.WaitAsync(TimeSpan.FromSeconds(5), Ct));
    }

    [Fact]
    public async Task 背景子程序握住輸出時仍會結束()
    {
        var watch = Stopwatch.StartNew();
        Assert.Equal(0, await Run(["leave-child"]).WaitAsync(TimeSpan.FromSeconds(10), Ct));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(4), $"花了 {watch.Elapsed}");
        Assert.Equal("done", Out);
    }

    [Theory, InlineData("a&calc"), InlineData("%PATH%"), InlineData("q\""), InlineData("a|b"), InlineData("a^b"), InlineData("a\nb"), InlineData("a!b"), InlineData("a>b")]
    public async Task 批次檔參數含特殊字元時拒絕(string arg)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 有批次檔");
        await Assert.ThrowsAsync<CommandException>(() => Run([arg], exe: Script("t.cmd")));
        Assert.Equal("", Out);
    }

    [Fact]
    public async Task 批次檔一般參數可執行()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 有批次檔");
        Assert.Equal(0, await Run(["hello", "a b"], exe: Script("t.cmd")));
        Assert.Equal("hello \"a b\"", Out.Trim());
    }

    [Fact]
    public async Task 接收端很慢時結束後的輸出不遺失()
    {
        await CommandRunner.RunAsync(Request(Tool, ["secret"]), "zzsecret", Env, async (error, data) => { await Task.Delay(2500, Ct); await Collect(error, data); }, Ct);
        Assert.Equal(("a [REDACTED] b", "err [REDACTED]"), (Out, Err));
    }
}
