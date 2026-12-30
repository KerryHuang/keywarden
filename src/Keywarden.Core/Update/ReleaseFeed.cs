using System.Text.Json;
using System.Text.RegularExpressions;

namespace Keywarden.Core.Update;

public sealed record ReleaseAsset(Version Version, string Name, Uri Url, string Sha256);

/// <summary>從 GitHub 的「最新發布」選出這個平台的安裝檔。</summary>
public static partial class ReleaseFeed
{
    public static readonly Uri Latest = new("https://api.github.com/repos/KerryHuang/keywarden/releases/latest");
    const string Downloads = "https://github.com/KerryHuang/keywarden/releases/download/";

    /// <returns>沒有比 <paramref name="current"/> 新的正式版時為 null。</returns>
    /// <exception cref="InvalidDataException">有新版但資訊不完整或不可信，例如檔案還沒上傳完。</exception>
    public static ReleaseAsset? Parse(string json, Version current, string suffix)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean()) return null;
            if (!Version.TryParse(root.GetProperty("tag_name").GetString()?.TrimStart('v'), out var version)) throw Invalid();
            version = ThreeParts(version);
            if (version <= ThreeParts(current)) return null;
            var asset = root.GetProperty("assets").EnumerateArray().First(a => a.GetProperty("name").GetString()?.EndsWith(suffix, StringComparison.Ordinal) == true);
            var name = asset.GetProperty("name").GetString()!;
            var url = new Uri(asset.GetProperty("browser_download_url").GetString() ?? "");
            var digest = Digest().Match(asset.GetProperty("digest").GetString() ?? "");
            // AbsoluteUri 已消去 ../，不能藉此跳到別的 repo
            if (!FileName().IsMatch(name) || !digest.Success || !url.AbsoluteUri.StartsWith(Downloads, StringComparison.Ordinal)) throw Invalid();
            return new(version, name, url, digest.Groups[1].Value.ToLowerInvariant());
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or UriFormatException) { throw Invalid(); }
    }

    static InvalidDataException Invalid() => new(T("新版的資訊不完整，請稍後再試"));

    static Version ThreeParts(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    [GeneratedRegex(@"^sha256:([0-9a-fA-F]{64})\z")]
    private static partial Regex Digest();

    // 會當成本機檔名使用，不接受路徑；開頭固定，清理時才認得
    [GeneratedRegex(@"^keywarden-[A-Za-z0-9][A-Za-z0-9.\-]*\z")]
    private static partial Regex FileName();
}
