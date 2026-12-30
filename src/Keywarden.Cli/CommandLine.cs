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
    public static string Usage => string.Join("\n",
        T("用法："),
        "  " + T("kw list [--env 環境]"),
        "  " + T("kw run 帳密 [--set 變數=欄位]... -- 程式 [參數]..."),
        "  kw mcp",
        "",
        T("帳密是「名稱/環境」或 kw list 顯示的識別碼。欄位是 host、account、password。"),
        T("沒有 --set 時放入 KW_HOST、KW_ACCOUNT、KW_PASSWORD 三個環境變數。"),
        "",
        T("kw 自己的結束碼："),
        "  2    " + T("用法錯誤"),
        "  120  " + T("keywarden 沒有執行"),
        "  121  " + T("已上鎖"),
        "  122  " + T("使用者拒絕"),
        "  123  " + T("逾時未回應"),
        "  124  " + T("找不到或不只一筆"),
        "  125  " + T("要求無效或無法啟動"),
        T("其他結束碼來自目標程式。"));

    static readonly string[] Fields = ["host", "account", "password"];

    public static Dictionary<string, string> DefaultVariables => new() { ["KW_HOST"] = "host", ["KW_ACCOUNT"] = "account", ["KW_PASSWORD"] = "password" };

    public static Invocation Parse(string[] args) => args switch
    {
        [] or ["--help" or "-h" or "help", ..] => new HelpInvocation(),
        ["list"] => new ListInvocation(null),
        ["list", "--env", var environment] => new ListInvocation(environment),
        ["list", "--env"] => throw new UsageException(T("--env 後面要接環境名稱")),
        ["mcp"] => new McpInvocation(),
        ["run", .. var rest] => ParseRun(rest),
        ["list" or "mcp", var extra, ..] => throw new UsageException(T("多餘的參數：{0}", extra)),
        _ => throw new UsageException(T("沒有這個指令：{0}", args[0])),
    };

    static RunInvocation ParseRun(string[] args)
    {
        // 只認第一個 --，之後全部屬於目標程式
        var separator = Array.IndexOf(args, "--");
        if (separator < 0) throw new UsageException(T("帳密與程式之間要有 --"));
        var (options, command) = (args[..separator], args[(separator + 1)..]);
        if (options.Length == 0) throw new UsageException(T("沒有指定帳密"));
        if (command.Length == 0) throw new UsageException(T("-- 後面沒有指定程式"));

        var variables = new Dictionary<string, string>();
        for (var i = 1; i < options.Length; i += 2)
        {
            if (options[i] != "--set") throw new UsageException(T("多餘的參數：{0}", options[i]));
            if (i + 1 >= options.Length || options[i + 1].Split('=', 2) is not [{ Length: > 0 } name, var field]) throw new UsageException(T("--set 的格式是 變數=欄位"));
            if (!Fields.Contains(field)) throw new UsageException(T("沒有「{0}」這個欄位，只能用 host、account、password", field));
            if (!variables.TryAdd(name, field)) throw new UsageException(T("變數重複：{0}", name));
        }
        return new(options[0], command[0], command[1..], variables.Count > 0 ? variables : DefaultVariables);
    }
}
