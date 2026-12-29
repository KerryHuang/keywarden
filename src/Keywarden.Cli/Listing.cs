using Keywarden.Core.Broker;

namespace Keywarden.Cli;

static class Listing
{
    /// <summary>以 Tab 分隔，方便腳本處理；欄位內的換行與 Tab 換成空白。</summary>
    public static string Format(IReadOnlyCollection<CredentialInfo> items) => items.Count == 0 ? "沒有帳密"
        : string.Join("\n", items.Select(i => string.Join("\t", new[] { i.Id, $"{i.Name}/{i.Environment}", i.Host, i.Description }.Select(t => t.ReplaceLineEndings(" ").Replace('\t', ' '))))
            .Prepend("識別碼\t名稱/環境\t主機\t說明"));
}
