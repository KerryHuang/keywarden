using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Keywarden.Core.Vault;

namespace Keywarden.Tests;

public sealed class SealedFileTests
{
    const string Password = "correct horse 密碼";
    static readonly KdfParams Fast = new(8192, 1);
    static readonly byte[] Plain = Encoding.UTF8.GetBytes("""{"name":"資料庫","host":"db.example"}""");
    readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

    byte[] SealPlain(KdfParams? kdf = null) => SealedFile.Seal(FileKind.Vault, Plain, _key, KeySlot.Create(Password, _key, kdf ?? Fast));

    static int HeaderEnd(byte[] file) => 8 + BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(4));

    [Fact]
    public void 用密碼與金鑰都能開啟()
    {
        var file = SealPlain();
        var byPassword = SealedFile.OpenWithPassword(FileKind.Vault, file, Password);
        Assert.Equal(Plain, byPassword.Plain);
        Assert.Equal(_key, byPassword.DataKey);
        Assert.Equal(Plain, SealedFile.OpenWithKey(FileKind.Vault, file, _key).Plain);
    }

    [Fact]
    public void 預設參數可以開啟() =>
        Assert.Equal(Plain, SealedFile.OpenWithPassword(FileKind.Vault, SealPlain(KdfParams.Default), Password).Plain);

    [Fact]
    public void 密碼的組合字元寫法不同仍可開啟()
    {
        var file = SealedFile.Seal(FileKind.Vault, Plain, _key, KeySlot.Create("caf\u00e9 long password", _key, Fast));
        Assert.Equal(Plain, SealedFile.OpenWithPassword(FileKind.Vault, file, "cafe\u0301 long password").Plain);
    }

    [Fact]
    public void 每次封存的內容都不同()
    {
        var slot = KeySlot.Create(Password, _key, Fast);
        Assert.NotEqual(SealedFile.Seal(FileKind.Vault, Plain, _key, slot), SealedFile.Seal(FileKind.Vault, Plain, _key, slot));
    }

    [Theory, InlineData("db.example"), InlineData("資料庫")]
    public void 檔案中找不到明文(string text) => Assert.Equal(-1, SealPlain().AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void 改動任一位元組都無法開啟()
    {
        var file = SealPlain();
        for (var i = 0; i < file.Length; i++)
        {
            var bad = (byte[])file.Clone();
            bad[i] ^= 1;
            Assert.Throws<SealedFileException>(() => SealedFile.OpenWithKey(FileKind.Vault, bad, _key));
        }
    }

    [Fact]
    public void 改動檔頭後用密碼也無法開啟()
    {
        var file = SealPlain();
        for (var i = 8; i < HeaderEnd(file); i += 7)
        {
            var bad = (byte[])file.Clone();
            bad[i] ^= 1;
            Assert.Throws<SealedFileException>(() => SealedFile.OpenWithPassword(FileKind.Vault, bad, Password));
        }
    }

    [Theory, InlineData(0), InlineData(3), InlineData(20)]
    public void 截斷的檔案會拋錯(int length) =>
        Assert.Throws<SealedFileException>(() => SealedFile.OpenWithPassword(FileKind.Vault, SealPlain()[..length], Password));

    [Fact]
    public void 匯出檔不能當成保管檔開啟()
    {
        var export = SealedFile.Seal(FileKind.Export, Plain, _key, KeySlot.Create(Password, _key, Fast));
        Assert.Throws<SealedFileException>(() => SealedFile.OpenWithKey(FileKind.Vault, export, _key));
    }

    [Theory, InlineData(1048577, 1), InlineData(8192, 11)]
    public void 檔頭要求過多資源時拒絕(int memory, int passes)
    {
        var slot = KeySlot.Create(Password, _key, Fast) with { Kdf = new(memory, passes) };
        var file = SealedFile.Seal(FileKind.Vault, Plain, _key, slot);
        var error = Assert.Throws<SealedFileException>(() => SealedFile.OpenWithPassword(FileKind.Vault, file, Password));
        Assert.Contains("金鑰推導參數", error.Message);
    }

    [Fact]
    public void 密碼錯誤的訊息同時提到檔案損壞()
    {
        var error = Assert.Throws<SealedFileException>(() => SealedFile.OpenWithPassword(FileKind.Vault, SealPlain(), "wrong password!!"));
        Assert.Equal("密碼錯誤，或檔案已損壞", error.Message);
    }
}
