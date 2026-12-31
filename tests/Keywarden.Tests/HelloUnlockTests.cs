using System.Text.Json.Nodes;
using Keywarden.Core.Keys;

namespace Keywarden.Tests;

public sealed class HelloUnlockTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly FakeUserKey _key = new();
    readonly HelloUnlock _hello;
    readonly byte[] _data = [.. Enumerable.Range(1, 32).Select(i => (byte)(i * 7))];
    static CancellationToken Ct => TestContext.Current.CancellationToken;
    string FilePath => _dir["hello.json"];

    public HelloUnlockTests() => _hello = new(_key, FilePath);
    public void Dispose() => _dir.Dispose();

    UserKeyError LoadError() => Assert.Throws<UserKeyException>(() => _hello.Load("測試", Ct)).Error;

    [Fact]
    public void 開啟後可取回同一把金鑰()
    {
        Assert.False(_hello.Enabled);
        _hello.Enable(_data, "測試", Ct);
        Assert.True(_hello.Enabled);
        Assert.Equal(_data, new HelloUnlock(_key, FilePath).Load("測試", Ct));
    }

    [Fact]
    public void 檔案不含資料金鑰與秘密()
    {
        _hello.Enable(_data, "測試", Ct);
        var file = File.ReadAllText(FilePath);
        foreach (var secret in new[] { _data, _key.LastSecret! })
        {
            Assert.DoesNotContain(Convert.ToHexString(secret), file, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Convert.ToBase64String(secret).TrimEnd('='), file);
        }
    }

    [Theory, InlineData(UserKeyError.Canceled), InlineData(UserKeyError.Unavailable)]
    public void 取消開啟時不留下檔案(UserKeyError error)
    {
        _hello.Enable(_data, "測試", Ct); // 重新設定時，舊檔也不能留著
        _key.Fail = error;
        Assert.Equal(error, Assert.Throws<UserKeyException>(() => _hello.Enable(_data, "測試", Ct)).Error);
        Assert.False(_hello.Enabled);
        Assert.Null(_key.Hardware);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{\"Version\":1")]
    [InlineData("{}")]
    [InlineData("{\"Version\":1,\"Platform\":\"fake\",\"State\":\"\",\"Nonce\":\"\",\"Wrapped\":\"\"}")]
    [InlineData("{\"Version\":1,\"Platform\":\"fake\",\"State\":\"%%\",\"Nonce\":null,\"Wrapped\":3}")]
    public void 檔案內容不合格式時回報失效(string content)
    {
        _hello.Enable(_data, "測試", Ct);
        File.WriteAllText(FilePath, content);
        Assert.Equal(UserKeyError.Lost, LoadError());
        Assert.True(_hello.Enabled);
    }

    [Theory, InlineData("Version"), InlineData("Platform"), InlineData("State"), InlineData("Nonce"), InlineData("Wrapped")]
    public void 檔案被改過時回報失效(string field)
    {
        _hello.Enable(_data, "測試", Ct);
        var json = JsonNode.Parse(File.ReadAllText(FilePath))!;
        json[field] = field switch { "Version" => 99, "Platform" => "other", _ => Flip(json[field]!.GetValue<string>()) };
        File.WriteAllText(FilePath, json.ToJsonString());
        Assert.Equal(UserKeyError.Lost, LoadError());

        static string Flip(string base64) { var b = Convert.FromBase64String(base64); b[0] ^= 1; return Convert.ToBase64String(b); }
    }

    [Fact]
    public void 硬體金鑰換掉或不見時回報失效()
    {
        _hello.Enable(_data, "測試", Ct);
        _key.Hardware = new byte[32];
        Assert.Equal(UserKeyError.Lost, LoadError());
        _key.Hardware = null;
        Assert.Equal(UserKeyError.Lost, LoadError());
    }

    [Theory, InlineData(UserKeyError.Canceled), InlineData(UserKeyError.Unavailable)]
    public void 取消與暫時不能用照原樣回報且之後仍可用(UserKeyError error)
    {
        _hello.Enable(_data, "測試", Ct);
        _key.Fail = error;
        Assert.Equal(error, LoadError());
        _key.Fail = null;
        Assert.Equal(_data, _hello.Load("測試", Ct));
    }

    [Fact]
    public void 重新包住後取回新的金鑰()
    {
        _hello.Enable(_data, "測試", Ct);
        var (hardware, prompts) = (_key.Hardware, _key.Prompts);
        byte[] next = [.. _data.Reverse()];
        _hello.Rewrap(next, "測試", Ct);
        Assert.Equal((hardware, prompts + 1), (_key.Hardware, _key.Prompts));
        Assert.Equal(next, _hello.Load("測試", Ct));
    }

    [Fact]
    public void 關閉會刪除檔案與硬體金鑰且可重複()
    {
        _hello.Enable(_data, "測試", Ct);
        _hello.Disable();
        _hello.Disable();
        Assert.False(_hello.Enabled);
        Assert.Null(_key.Hardware);
    }
}
