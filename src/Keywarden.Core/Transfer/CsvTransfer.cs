using System.Collections.Immutable;
using System.Text;
using Keywarden.Core.Vault;

namespace Keywarden.Core.Transfer;

/// <summary>明文 CSV（RFC 4180）。內容含密碼，呼叫端要先警告使用者。</summary>
public static class CsvTransfer
{
    // 屬於檔案格式，不放進翻譯檔
    static readonly string[] ChineseHeaders = ["名稱", "環境", "主機", "帳號", "密碼", "說明", "類別"];
    static readonly string[] EnglishHeaders = ["Name", "Environment", "Host", "Account", "Password", "Description", "Category"];

    public static byte[] Write(VaultData data)
    {
        var text = new StringBuilder();
        void Line(params string[] fields) => text.AppendJoin(',', fields.Select(Quote)).Append("\r\n");
        Line(Lang.IsEnglish ? EnglishHeaders : ChineseHeaders);
        foreach (var e in data.Entries) Line(e.Name, e.Environment, e.Host, e.Account, e.Password, e.Description, e.Category);
        return [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(text.ToString())];
    }

    static string Quote(string v) =>
        v.AsSpan().ContainsAny(",\"\r\n") || v != v.Trim() ? $"\"{v.Replace("\"", "\"\"")}\"" : v;

    public static ImportSource Read(byte[] file)
    {
        string text;
        try { text = new UTF8Encoding(false, true).GetString(file).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException) { throw new ImportFormatException(T("檔案不是 UTF-8 編碼，請另存為 UTF-8 的 CSV 再匯入")); }

        var records = Parse(text);
        var header = records.Count > 0 ? records[0].Fields.Select(h => h.Trim()).ToArray() : [];
        // 兩種標題都接受，但一個檔案只能用一種
        var (headers, other) = EnglishHeaders.Intersect(header).Count() > ChineseHeaders.Intersect(header).Count() ? (EnglishHeaders, ChineseHeaders) : (ChineseHeaders, EnglishHeaders);
        // 最後的類別可以沒有：0.2.1 以前匯出的檔案沒有這一欄
        var missing = headers[..^1].Except(header).ToList();
        if (missing.Count > 0) throw new ImportFormatException(T("CSV 缺少欄位標題：{0}", string.Join(T("、"), missing)));
        // 不能當成沒有類別而默默漏掉
        if (header.Contains(other[^1])) throw new ImportFormatException(T("CSV 的欄位標題混用了兩種語言：{0}", other[^1]));
        var index = headers.Select(h => Array.IndexOf(header, h)).ToArray();

        var rows = ImmutableArray.CreateBuilder<ImportRow>();
        foreach (var (line, f) in records.Skip(1))
        {
            if (f.Count != header.Length) throw new ImportFormatException(T("第 {0} 列的欄位數是 {1}，應為 {2}", line, f.Count, header.Length));
            rows.Add(new(line, new("", f[index[0]], f[index[1]], f[index[2]], f[index[3]], f[index[4]], f[index[5]], default) { Category = index[6] < 0 ? "" : f[index[6]] }));
        }
        return new(rows.ToImmutable(), []);
    }

    /// <summary>列號與試算表一致：引號內的換行不另計一列，空白列計入但略過。錯誤訊息只寫列號，不夾帶內容。</summary>
    static List<(int Line, List<string> Fields)> Parse(string s)
    {
        var records = new List<(int, List<string>)>();
        for (int i = 0, line = 1; i < s.Length; line++)
        {
            var fields = new List<string>();
            while (true)
            {
                var field = new StringBuilder();
                if (i < s.Length && s[i] == '"')
                {
                    for (i++; ; i++)
                    {
                        if (i >= s.Length) throw new ImportFormatException(T("第 {0} 列的引號沒有結束", line));
                        if (s[i] != '"') field.Append(s[i]);
                        else if (i + 1 < s.Length && s[i + 1] == '"') field.Append(s[i++]);
                        else break;
                    }
                    i++;
                    if (i < s.Length && s[i] is not (',' or '\r' or '\n')) throw new ImportFormatException(T("第 {0} 列的引號後面有多餘內容", line));
                }
                else
                {
                    while (i < s.Length && s[i] is not (',' or '\r' or '\n')) field.Append(s[i++]);
                }
                fields.Add(field.ToString());
                if (i >= s.Length || s[i] != ',') break;
                i++;
            }
            if (i < s.Length && s[i] == '\r') i++;
            if (i < s.Length && s[i] == '\n') i++;
            if (fields is not [""]) records.Add((line, fields));
        }
        return records;
    }
}
