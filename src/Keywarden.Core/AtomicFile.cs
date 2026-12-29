namespace Keywarden.Core;

public static class AtomicFile
{
    /// <summary>先寫同目錄的隨機檔名再改名；失敗時只刪除自己建立的暫存檔。</summary>
    public static void Write(string path, byte[] content)
    {
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(content);
                stream.Flush(true);
            }
            File.Move(temp, path, true);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }
}
