using System.Security.Cryptography;
using Keywarden.App;
using Keywarden.Core;
using Keywarden.Core.Keys;
using Keywarden.Core.Vault;
using Microsoft.Extensions.Time.Testing;

namespace Keywarden.Tests;

/// <summary>記憶體版金鑰中心，可指定讀或寫失敗。</summary>
public sealed class FakeKeyStore : IKeyStore
{
    public byte[]? Key;
    public bool FailLoad, FailSave;
    public int Loads, FailLoadAfter = int.MaxValue;
    public Action? BeforeSave;
    public readonly HashSet<int> Threads = [];
    public void Save(ReadOnlySpan<byte> key) { Threads.Add(Environment.CurrentManagedThreadId); BeforeSave?.Invoke(); if (FailSave) throw new KeyStoreException("寫入失敗", 1); Key = key.ToArray(); }
    public byte[]? Load() { Loads++; Threads.Add(Environment.CurrentManagedThreadId); return FailLoad || Loads > FailLoadAfter ? throw new KeyStoreException("讀取失敗", 1) : Key?.ToArray(); }
    public void Delete() => Key = null;
}

/// <summary>記憶體版硬體金鑰；<see cref="OnPrompt"/> 代替使用者面前的驗證視窗。</summary>
public sealed class FakeUserKey : IUserKey
{
    public UserKeyStatus KeyStatus = UserKeyStatus.Available;
    public UserKeyError? Fail;
    public Action<CancellationToken>? OnPrompt;
    public byte[]? Hardware, LastSecret;
    public int Prompts;
    public readonly HashSet<int> Threads = [];

    public string Platform => "fake";
    public UserKeyStatus Status() { Threads.Add(Environment.CurrentManagedThreadId); return KeyStatus; }

    public UserKeySecret Create(string reason, CancellationToken cancel)
    {
        Hardware = RandomNumberGenerator.GetBytes(32);
        var state = RandomNumberGenerator.GetBytes(16);
        return new(state, Derive(state, reason, cancel));
    }

    public byte[] Derive(byte[] state, string reason, CancellationToken cancel)
    {
        Threads.Add(Environment.CurrentManagedThreadId);
        if (Hardware is not { } hardware) throw new UserKeyException(UserKeyError.Lost);
        Interlocked.Increment(ref Prompts);
        OnPrompt?.Invoke(cancel);
        if (Fail is { } error) throw new UserKeyException(error);
        var secret = HMACSHA256.HashData(hardware, state);
        LastSecret = [.. secret];
        return secret;
    }

    public void Delete() => Hardware = null;
}

/// <summary>真實的保管檔與控制器，放在暫存目錄；只有時間與金鑰中心是假的。</summary>
public sealed class VaultFixture : IDisposable
{
    public const string Password = "first password 1";
    public readonly TempDir Dir = new();
    public readonly FakeTimeProvider Time = new(new(2026, 12, 29, 9, 0, 0, TimeSpan.Zero));
    public readonly FakeKeyStore Keys = new();
    public readonly VaultStore Store;
    public readonly SettingsStore Settings;
    public readonly VaultController Vault;

    public VaultFixture()
    {
        Store = new(Dir["home"], new(8192, 1), Time);
        Settings = new(Dir["home/settings.json"]);
        Settings.Save(new(Language: Language.Chinese)); // 不受執行測試的電腦語言影響
        Vault = new(Store, Keys, Settings, Time);
    }

    public CredentialEntry Entry(string name = "資料庫", string env = "Staging", string host = "db.example", string account = "app", string password = "zzsecret", string description = "") =>
        new("", name, env, host, account, password, description, Time.GetUtcNow());

    public void CreateFile(params CredentialEntry[] entries)
    {
        using var s = Store.Create(Password);
        s.Save(entries.Aggregate(s.Data, (d, e) => d.Upsert(e)));
    }

    public void Dispose() { Vault.Dispose(); Dir.Dispose(); }
}
