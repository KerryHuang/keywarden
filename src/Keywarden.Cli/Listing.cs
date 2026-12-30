using Keywarden.Core.Broker;

namespace Keywarden.Cli;

static class Listing
{
    /// <summary>以 Tab 分隔，方便腳本處理；欄位內的換行與 Tab 換成空白。</summary>
    public static string Format(IReadOnlyCollection<CredentialInfo> items) => items.Count == 0 ? T("沒有帳密")
        : string.Join("\n", items.Select(i => string.Join("\t", new[] { i.Id, $"{i.Name}/{i.Environment}", i.Host, i.Description, i.Category }.Select(t => t.ReplaceLineEndings(" ").Replace('\t', ' '))))
            .Prepend(string.Join("\t", T("識別碼"), T("名稱/環境"), T("主機"), T("說明"), T("類別"))));
}
