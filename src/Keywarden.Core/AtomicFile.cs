namespace Keywarden.Core;

public static class AtomicFile
{
    /// <summary>先寫同目錄暫存檔再改名；失敗時刪除暫存檔，不留下寫到一半的內容。</summary>
    public static void Write(string path, byte[] content)
    {
        var temp = path + ".tmp";
        try
        {
            File.WriteAllBytes(temp, content);
            File.Move(temp, path, true);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }
}
