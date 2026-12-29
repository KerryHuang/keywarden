using System.Text;

namespace Keywarden.Core.Broker;

/// <summary>
/// 把輸出中與密碼相同的內容換成 [已遮蔽]，密碼被切在兩段之間也有效。
/// 只比對 UTF-8 與 UTF-16 原文；編碼過（base64、JSON 跳脫等）的不處理。
/// </summary>
public sealed class OutputMasker
{
    const string Mask = "[已遮蔽]";
    readonly (byte[] Secret, byte[] Mask)[] _patterns;
    byte[] _held = [];

    public OutputMasker(string secret) => _patterns = secret.Length == 0 ? [] :
        [.. new[] { Encoding.Unicode, Encoding.UTF8 }.Select(e => (e.GetBytes(secret), e.GetBytes(Mask)))];

    public byte[] Push(ReadOnlySpan<byte> data) => Process([.. _held, .. data], false);

    /// <summary>送出還在等待後續內容的尾段。</summary>
    public byte[] Finish() => Process(_held, true);

    byte[] Process(byte[] buffer, bool final)
    {
        var output = new List<byte>(buffer.Length);
        var i = 0;
        while (i < buffer.Length)
        {
            var rest = buffer.AsSpan(i);
            var matched = 0;
            var partial = false;
            foreach (var (secret, mask) in _patterns)
            {
                if (rest.StartsWith(secret)) { output.AddRange(mask); matched = secret.Length; break; }
                partial |= rest.Length < secret.Length && secret.AsSpan().StartsWith(rest);
            }
            if (matched > 0) { i += matched; continue; }
            if (partial && !final) break;
            output.Add(buffer[i++]);
        }
        _held = buffer[i..];
        return [.. output];
    }
}
