using System.Text;
using Keywarden.Core.Broker;

namespace Keywarden.Tests;

public sealed class OutputMaskerTests
{
    static byte[] Bytes(string s) => Encoding.UTF8.GetBytes(s);

    static string Whole(string secret, byte[] input)
    {
        var m = new OutputMasker(secret);
        return Encoding.UTF8.GetString([.. m.Push(input), .. m.Finish()]);
    }

    static string ByteByByte(string secret, byte[] input)
    {
        var m = new OutputMasker(secret);
        return Encoding.UTF8.GetString([.. input.SelectMany(b => m.Push([b])), .. m.Finish()]);
    }

    [Theory]
    [InlineData("secret", "x secret y secret", "x [REDACTED] y [REDACTED]")]
    [InlineData("secret", "secre secreX", "secre secreX")]
    [InlineData("aab", "aaab", "a[REDACTED]")]
    [InlineData("abab", "ababab", "[REDACTED]ab")]
    [InlineData("密碼字", "前密碼字後", "前[REDACTED]後")]
    [InlineData("", "abc", "abc")]
    public void 整段與逐byte輸入的遮蔽結果相同(string secret, string input, string expected)
    {
        Assert.Equal(expected, Whole(secret, Bytes(input)));
        Assert.Equal(expected, ByteByByte(secret, Bytes(input)));
    }

    [Fact]
    public void UTF16輸出也遮蔽()
    {
        var m = new OutputMasker("secret");
        byte[] result = [.. m.Push(Encoding.Unicode.GetBytes("x secret y")), .. m.Finish()];
        Assert.Equal(-1, result.AsSpan().IndexOf(Encoding.Unicode.GetBytes("secret")));
        Assert.StartsWith("x ", Encoding.Unicode.GetString(result));
    }

    [Fact]
    public void 與密碼無關的輸出不延遲() => Assert.Equal(Bytes("hello\n"), new OutputMasker("secret").Push(Bytes("hello\n")));

    [Fact]
    public void 系統編碼印出的中文密碼也遮蔽()
    {
        var big5 = CodePagesEncodingProvider.Instance.GetEncoding(950)!;
        var m = new OutputMasker("密碼字", big5);
        byte[] result = [.. m.Push(big5.GetBytes("前密碼字後")), .. m.Finish()];
        Assert.Equal("前[REDACTED]後", big5.GetString(result));
    }

    [Fact]
    public void 標記在Big5主控台也不是亂碼()
    {
        var big5 = CodePagesEncodingProvider.Instance.GetEncoding(950)!;
        var m = new OutputMasker("secret", big5);
        byte[] result = [.. m.Push(big5.GetBytes("密碼 secret 結束")), .. m.Finish()];
        Assert.Equal("密碼 [REDACTED] 結束", big5.GetString(result));
    }
}
