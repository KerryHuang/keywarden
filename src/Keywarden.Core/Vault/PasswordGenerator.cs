using System.Security.Cryptography;

namespace Keywarden.Core.Vault;

/// <summary>產生可以直接放進指令與連線字串的高強度密碼。</summary>
public static class PasswordGenerator
{
    public const int Length = 20;
    // 不含難分辨的 0、O、1、l、I；符號避開需要跳脫的
    const string Upper = "ABCDEFGHJKLMNPQRSTUVWXYZ", Lower = "abcdefghijkmnopqrstuvwxyz", Digits = "23456789", Symbols = "-_.";

    public static string Create()
    {
        while (true)
        {
            // 不符合就整組重抽，才不會讓某些組合比較容易出現
            var password = RandomNumberGenerator.GetString(Upper + Lower + Digits + Symbols, Length);
            if (new[] { Upper, Lower, Digits, Symbols }.All(set => password.Any(set.Contains))
                && !Symbols.Contains(password[0]) && !Symbols.Contains(password[^1])) return password;
        }
    }
}
