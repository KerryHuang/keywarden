namespace Keywarden.Cli;

public abstract record Invocation;
public sealed record ListInvocation(string? Environment) : Invocation;
/// <param name="Variables">環境變數名稱對應欄位。</param>
public sealed record RunInvocation(string Credential, string Executable, string[] Arguments, Dictionary<string, string> Variables) : Invocation;
public sealed record McpInvocation : Invocation;
public sealed record HelpInvocation : Invocation;

public sealed class UsageException(string message) : Exception(message);

public static class CommandLine
{
    public const string Usage = """
        用法：
          kw list [--env 環境]
          kw run 帳密 [--set 變數=欄位]... -- 程式 [參數]...
          kw mcp

        帳密   「名稱/環境」或 kw list 顯示的識別碼
        欄位   host、account、password
        沒有 --set 時放入 KW_HOST、KW_ACCOUNT、KW_PASSWORD 三個環境變數

        kw 自己的結束碼：
          2 用法錯誤    120 keywarden 沒有執行    121 已上鎖    122 拒絕
          123 逾時未回應    124 找不到或不只一筆    125 要求無效或無法啟動
        其他結束碼來自目標程式。
        """;

    static readonly string[] Fields = ["host", "account", "password"];

    public static Dictionary<string, string> DefaultVariables => new() { ["KW_HOST"] = "host", ["KW_ACCOUNT"] = "account", ["KW_PASSWORD"] = "password" };

    public static Invocation Parse(string[] args) => args switch
    {
        [] or ["--help" or "-h" or "help", ..] => new HelpInvocation(),
        ["list"] => new ListInvocation(null),
        ["list", "--env", var environment] => new ListInvocation(environment),
        ["list", "--env"] => throw new UsageException("--env 後面要接環境名稱"),
        ["mcp"] => new McpInvocation(),
        ["run", .. var rest] => ParseRun(rest),
        ["list" or "mcp", var extra, ..] => throw new UsageException($"多餘的參數：{extra}"),
        _ => throw new UsageException($"沒有這個指令：{args[0]}"),
    };

    static RunInvocation ParseRun(string[] args)
    {
        // 只認第一個 --，之後全部屬於目標程式
        var separator = Array.IndexOf(args, "--");
        if (separator < 0) throw new UsageException("帳密與程式之間要有 --");
        var (options, command) = (args[..separator], args[(separator + 1)..]);
        if (options.Length == 0) throw new UsageException("沒有指定帳密");
        if (command.Length == 0) throw new UsageException("-- 後面沒有指定程式");

        var variables = new Dictionary<string, string>();
        for (var i = 1; i < options.Length; i += 2)
        {
            if (options[i] != "--set") throw new UsageException($"多餘的參數：{options[i]}");
            if (i + 1 >= options.Length || options[i + 1].Split('=', 2) is not [{ Length: > 0 } name, var field]) throw new UsageException("--set 的格式是 變數=欄位");
            if (!Fields.Contains(field)) throw new UsageException($"沒有「{field}」這個欄位，只能用 host、account、password");
            if (!variables.TryAdd(name, field)) throw new UsageException($"變數重複：{name}");
        }
        return new(options[0], command[0], command[1..], variables.Count > 0 ? variables : DefaultVariables);
    }
}
