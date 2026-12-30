using System.ComponentModel;
using System.Globalization;
using System.Text;
using Keywarden.Core.Broker;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Keywarden.Cli;

[McpServerToolType]
sealed class McpTools
{
    const int MaxOutput = 100_000;

    // 工具說明是給 AI 看的，固定用英文；回傳的訊息跟著使用者的語言設定
    [McpServerTool(Name = "list_credentials", ReadOnly = true), Description("Lists the credentials kept in keywarden: id, name, environment, host, description and category only. Accounts and passwords are not included, and no other tool returns them.")]
    public static async Task<CallToolResult> List([Description("Only list this environment, e.g. Staging. Omit for all.")] string? environment = null, CancellationToken cancel = default)
    {
        BrokerClient.UseLanguageSetting();
        return await BrokerClient.SendAsync(new ListCredentials(environment), _ => Task.CompletedTask, cancel) switch
        {
            CredentialList list => Result(Listing.Format(list.Items)),
            var other => Error(other),
        };
    }

    [McpServerTool(Name = "run_with_credential", Destructive = true), Description("""
        Runs a program with a credential, which is passed to it in environment variables. The user sees the full command in a keywarden window and decides whether to allow it, which can take up to two minutes. If it is denied, do not ask again.
        The program is started directly, without a shell: no pipes, redirection or $variables, and do not expand the password variable into the arguments. Passwords in the output are redacted.
        """)]
    public static async Task<CallToolResult> Run(McpServer server,
        [Description("\"name/environment\" or the id from list_credentials")] string credential,
        [Description("Program name (searched in PATH) or path")] string executable,
        [Description("Arguments, one per element")] string[]? arguments = null,
        [Description("Absolute path of the working directory. Defaults to the MCP server's directory.")] string? workingDirectory = null,
        [Description("Environment variable name to field (host, account, password), e.g. {\"DB_PASSWORD\":\"password\"}. Defaults to KW_HOST, KW_ACCOUNT and KW_PASSWORD.")] Dictionary<string, string>? variables = null,
        CancellationToken cancel = default)
    {
        BrokerClient.UseLanguageSetting();
        var (stdout, stderr) = (new Capture(), new Capture());
        var command = BrokerClient.Command(credential, executable, arguments ?? [], workingDirectory ?? Environment.CurrentDirectory,
            variables is { Count: > 0 } ? variables : CommandLine.DefaultVariables, $"{server.ClientInfo?.Name ?? "unnamed"} (MCP)");
        var reply = await BrokerClient.SendAsync(command, part => { (part.Error ? stderr : stdout).Add(part.Data); return Task.CompletedTask; }, cancel);
        if (reply is not Exited exited) return Error(reply);
        var text = new StringBuilder(T("結束碼 {0}", exited.Code));
        if (stdout.Any) text.Append("\n\n[stdout]\n").Append(stdout);
        if (stderr.Any) text.Append("\n\n[stderr]\n").Append(stderr);
        return Result(text.ToString());
    }

    static CallToolResult Result(string text, bool error = false) => new() { Content = [new TextContentBlock { Text = text }], IsError = error };
    static CallToolResult Error(ServerMessage message) => Result(message is Failed failed ? failed.Message : T("收到不認得的回應"), true);

    /// <summary>只留前 100 KB，後面照收但丟棄，讓程式能跑完。</summary>
    sealed class Capture
    {
        readonly MemoryStream _kept = new();
        long _total;
        public bool Any => _total > 0;

        public void Add(byte[] data)
        {
            _total += data.Length;
            _kept.Write(data, 0, (int)Math.Min(data.Length, MaxOutput - _kept.Length));
        }

        public override string ToString() => Decode(_kept.ToArray()) + (_total > _kept.Length ? "\n" + T("[已截斷：共 {0:N0} bytes，只顯示前 {1:N0}]", _total, _kept.Length) : "");
    }

    /// <summary>先當 UTF-8；不是的話，Windows 上改用系統的 OEM 編碼（例如 cp950）。</summary>
    static string Decode(byte[] bytes)
    {
        try
        {
            // 截斷處可能切在字元中間，所以用 Decoder 且不要求結尾完整
            var decoder = new UTF8Encoding(false, true).GetDecoder();
            var chars = new char[bytes.Length];
            return new(chars, 0, decoder.GetChars(bytes, 0, bytes.Length, chars, 0, false));
        }
        catch (DecoderFallbackException) when (OperatingSystem.IsWindows())
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage)?.GetString(bytes) ?? Encoding.UTF8.GetString(bytes);
        }
        catch (DecoderFallbackException) { return Encoding.UTF8.GetString(bytes); }
    }
}
