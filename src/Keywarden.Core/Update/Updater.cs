using System.Security.Cryptography;

namespace Keywarden.Core.Update;

public abstract record UpdateCheck;
public sealed record UpToDate : UpdateCheck;
/// <summary>新版已下載，雜湊與 GitHub 提供的相同。</summary>
public sealed record Ready(Version Version, string Path, string Sha256) : UpdateCheck;
/// <param name="Reason">可以直接告訴使用者的原因。</param>
public sealed record CheckFailed(string Reason) : UpdateCheck;

/// <param name="Total">伺服器沒有提供大小時為 null。</param>
public sealed record DownloadProgress(long Received, long? Total);

/// <summary>檢查並下載新版，不負責安裝。同時只能有一個檢查在執行。</summary>
/// <param name="directory">下載位置。</param>
/// <param name="suffix">這個平台的安裝檔檔名結尾。</param>
public sealed class Updater(HttpClient http, string directory, Version current, string suffix)
{
    static readonly TimeSpan Limit = TimeSpan.FromMinutes(15);

    public async Task<UpdateCheck> CheckAsync(CancellationToken cancel, IProgress<DownloadProgress>? progress = null)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(Limit);
        try
        {
            using var feed = await SendAsync(ReleaseFeed.Latest, limit.Token);
            var asset = ReleaseFeed.Parse(await feed.Content.ReadAsStringAsync(limit.Token), current, suffix);
            Clean(asset?.Name);
            if (asset is null) return new UpToDate();
            var ready = new Ready(asset.Version, Path.Combine(directory, asset.Name), asset.Sha256);
            if (await VerifyAsync(ready)) return ready;

            Directory.CreateDirectory(directory);
            var part = ready.Path + ".part";
            await using (var file = File.Create(part))
            {
                using var response = await SendAsync(asset.Url, limit.Token);
                await CopyAsync(response.Content, file, progress, limit.Token);
            }
            if (!await VerifyAsync(ready with { Path = part }))
            {
                Clean(null);
                return new CheckFailed(T("下載的檔案和 GitHub 提供的雜湊不符，已刪除"));
            }
            File.Move(part, ready.Path, true);
            return ready;
        }
        catch (InvalidDataException e) { return new CheckFailed(e.Message); }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            cancel.ThrowIfCancellationRequested();
            return new CheckFailed(T("無法連線到 GitHub，請稍後再試"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new CheckFailed(T("無法讀寫檔案：{0}", e.Message)); }
    }

    /// <summary>每多 1% 才回報一次；不知道大小時每多 1 MB。</summary>
    static async Task CopyAsync(HttpContent content, Stream file, IProgress<DownloadProgress>? progress, CancellationToken cancel)
    {
        long? total = content.Headers.ContentLength is > 0 and var length ? length : null;
        await using var body = await content.ReadAsStreamAsync(cancel);
        var buffer = new byte[81920];
        long received = 0, reported = -1;
        while (true)
        {
            var step = total is { } all ? received * 100 / all : received >> 20;
            if (step != reported) progress?.Report(new(received, total));
            reported = step;
            int read;
            try { read = await body.ReadAsync(buffer, cancel); }
            catch (IOException e) { throw new HttpRequestException(e.Message, e); } // 和寫檔失敗分開說明
            if (read == 0) return;
            await file.WriteAsync(buffer.AsMemory(0, read), cancel);
            received += read;
        }
    }

    /// <summary>檔案內容是否仍與發布時的雜湊相同；安裝前再確認一次。</summary>
    public async Task<bool> VerifyAsync(Ready update)
    {
        try
        {
            await using var file = File.OpenRead(update.Path);
            return Convert.ToHexStringLower(await SHA256.HashDataAsync(file)) == update.Sha256;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>刪除下載檔，<paramref name="keep"/> 除外；安裝程式還沒結束時刪不掉，留到下次。</summary>
    void Clean(string? keep)
    {
        if (!Directory.Exists(directory)) return;
        foreach (var file in Directory.EnumerateFiles(directory, "keywarden-*").Where(f => Path.GetFileName(f) != keep))
            try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    async Task<HttpResponseMessage> SendAsync(Uri url, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("keywarden");
        var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        try { return response.EnsureSuccessStatusCode(); }
        catch { response.Dispose(); throw; }
    }
}
