using System.Text;
using Keywarden.Core.Broker;
using Keywarden.Core.Vault;

namespace Keywarden.Tests;

public sealed class AuditTests : IDisposable
{
    readonly VaultFixture _f = new();
    public void Dispose() => _f.Dispose();

    AuditRecord Record(string arg, DateTimeOffset? at = null) => new(at ?? _f.Time.GetUtcNow(), "測試",
        UseRequest.For(_f.Entry() with { Id = "abc234" }, "/bin/tool", [arg], "/w", new Dictionary<string, string>()), UseOutcome.Allowed, 0);

    static IEnumerable<string> Args(VaultSession s) => s.ReadAudit().Select(r => r.Request.Arguments[0]);

    [Fact]
    public void 紀錄加密且目錄中找不到明文()
    {
        using (var s = _f.Store.Create(VaultFixture.Password)) { Assert.Empty(s.ReadAudit()); s.AppendAudit(Record("zzargument")); }
        using var again = _f.Store.Unlock(VaultFixture.Password);
        Assert.Equal(["zzargument"], Args(again));
        foreach (var f in Directory.GetFiles(_f.Dir.Root, "*", SearchOption.AllDirectories)) Assert.Equal(-1, File.ReadAllBytes(f).AsSpan().IndexOf("zzargument"u8));
    }

    [Fact]
    public void 紀錄保留90天()
    {
        using var s = _f.Store.Create(VaultFixture.Password);
        s.AppendAudit(Record("old"));
        _f.Time.Advance(TimeSpan.FromDays(89));
        s.AppendAudit(Record("mid"));
        Assert.Equal(["old", "mid"], Args(s));
        _f.Time.Advance(TimeSpan.FromDays(2));
        s.AppendAudit(Record("new"));
        Assert.Equal(["mid", "new"], Args(s));
    }

    [Fact]
    public void 變更主密碼後紀錄仍可讀()
    {
        using var s = _f.Store.Create(VaultFixture.Password);
        s.AppendAudit(Record("kept"));
        s.ChangePassword("second password 2");
        Assert.Equal(["kept"], Args(s));
        using var again = _f.Store.Unlock("second password 2");
        Assert.Equal(["kept"], Args(again));
    }

    [Fact]
    public void 紀錄檔損壞時改名保留並重新開始()
    {
        using var s = _f.Store.Create(VaultFixture.Password);
        File.WriteAllText(_f.Dir["home/audit.kwa"], "damaged");
        s.AppendAudit(Record("new"));
        Assert.Equal(["new"], Args(s));
        Assert.Equal("damaged", File.ReadAllText(Assert.Single(Directory.GetFiles(_f.Dir["home"], "audit.damaged-*.kwa"))));
    }
}
