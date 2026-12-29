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

    [McpServerTool(Name = "list_credentials", ReadOnly = true), Description("列出 keywarden 保管的帳密，只有識別碼、名稱、環境、主機與說明。不提供帳號與密碼，也沒有其他工具可以取得。")]
    public static async Task<CallToolResult> List([Description("只列這個環境，例如 Staging；省略則全部")] string? environment = null, CancellationToken cancel = default) =>
        await BrokerClient.SendAsync(new ListCredentials(environment), _ => Task.CompletedTask, cancel) switch
        {
            CredentialList list => Result(Listing.Format(list.Items)),
            var other => Error(other),
        };

    [McpServerTool(Name = "run_with_credential", Destructive = true), Description("""
        用指定的帳密執行一個程式，帳密以環境變數交給它。使用者會在 keywarden 視窗看到完整指令並決定是否核准，可能要等上兩分鐘；被拒絕時不要重複要求。
        直接執行程式，不經過 shell：不能用管線、重新導向或 $變數，也不要把密碼變數展開到參數裡。輸出中的密碼會被遮蔽。
        """)]
    public static async Task<CallToolResult> Run(McpServer server,
        [Description("「名稱/環境」或 list_credentials 的識別碼")] string credential,
        [Description("程式名稱（從 PATH 尋找）或路徑")] string executable,
        [Description("參數，每個元素一個")] string[]? arguments = null,
        [Description("工作目錄的絕對路徑；省略則用 MCP server 的目錄")] string? workingDirectory = null,
        [Description("環境變數名稱對應欄位（host、account、password），例如 {\"DB_PASSWORD\":\"password\"}；省略則放入 KW_HOST、KW_ACCOUNT、KW_PASSWORD")] Dictionary<string, string>? variables = null,
        CancellationToken cancel = default)
    {
        var (stdout, stderr) = (new Capture(), new Capture());
        var command = BrokerClient.Command(credential, executable, arguments ?? [], workingDirectory ?? Environment.CurrentDirectory,
            variables is { Count: > 0 } ? variables : CommandLine.DefaultVariables, $"{server.ClientInfo?.Name ?? "未具名"}（MCP）");
        var reply = await BrokerClient.SendAsync(command, part => { (part.Error ? stderr : stdout).Add(part.Data); return Task.CompletedTask; }, cancel);
        if (reply is not Exited exited) return Error(reply);
        var text = new StringBuilder($"結束碼 {exited.Code}");
        if (stdout.Any) text.Append("\n\n[stdout]\n").Append(stdout);
        if (stderr.Any) text.Append("\n\n[stderr]\n").Append(stderr);
        return Result(text.ToString());
    }

    static CallToolResult Result(string text, bool error = false) => new() { Content = [new TextContentBlock { Text = text }], IsError = error };
    static CallToolResult Error(ServerMessage message) => Result(message is Failed failed ? failed.Message : "收到不認得的回應", true);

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

        public override string ToString() => Decode(_kept.ToArray()) + (_total > _kept.Length ? $"\n[已截斷：共 {_total:N0} bytes，只顯示前 {_kept.Length:N0}]" : "");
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
