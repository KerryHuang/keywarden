using System.Buffers.Binary;
using System.Text.Json.Nodes;
using Keywarden.Core.Broker;

namespace Keywarden.Tests;

public sealed class ProtocolTests
{
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 訊息往返()
    {
        var s = new MemoryStream();
        await Wire.WriteAsync<ClientMessage>(s, new RunCommand("DB/Dev", "tool", ["a b", "中文", ""], "/w", new() { ["X"] = "password" }, new() { ["PATH"] = "/bin" }, "測試"), Ct);
        await Wire.WriteAsync<ServerMessage>(s, new Output(true, [0, 255, 10]), Ct);
        await Wire.WriteAsync<ServerMessage>(s, new Failed(BrokerError.Denied, "拒絕"), Ct);
        s.Position = 0;
        var run = Assert.IsType<RunCommand>(await Wire.ReadAsync<ClientMessage>(s, Ct));
        Assert.Equal(["a b", "中文", ""], run.Arguments);
        Assert.Equal(("password", "/bin", "測試"), (run.Variables["X"], run.CallerEnvironment["PATH"], run.Source));
        var output = Assert.IsType<Output>(await Wire.ReadAsync<ServerMessage>(s, Ct));
        Assert.True(output.Error);
        Assert.Equal([0, 255, 10], output.Data);
        Assert.Equal(new Failed(BrokerError.Denied, "拒絕"), await Wire.ReadAsync<ServerMessage>(s, Ct));
        Assert.Null(await Wire.ReadAsync<ServerMessage>(s, Ct));
    }

    [Theory, InlineData(4 * 1024 * 1024 + 1), InlineData(-1)]
    public async Task 長度不合理時拒絕(int length)
    {
        var header = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(header, length);
        await Assert.ThrowsAsync<InvalidDataException>(() => Wire.ReadAsync<ClientMessage>(new MemoryStream(header), Ct));
    }

    [Theory, InlineData("{}"), InlineData("not json"), InlineData("""{"$type":"run","Credential":"x"}""")]
    public async Task 內容不完整時拒絕(string json)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => Wire.ReadAsync<ClientMessage>(Frame(json), Ct));
    }

    static MemoryStream Frame(string json)
    {
        var s = new MemoryStream();
        var body = System.Text.Encoding.UTF8.GetBytes(json);
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        s.Write(header); s.Write(body); s.Position = 0;
        return s;
    }

    /// <summary>更新後舊的 kw 可能還在執行，要能和新版溝通。協定只能新增，不能改這個檔的既有內容。</summary>
    [Fact]
    public async Task v0_1的訊息仍可讀寫()
    {
        var recorded = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "protocol-v1.json"), Ct))!;
        foreach (var m in recorded["client"]!.AsArray()) await Check<ClientMessage>(m!);
        foreach (var m in recorded["server"]!.AsArray()) await Check<ServerMessage>(m!);

        static async Task Check<TMessage>(JsonNode old) where TMessage : class
        {
            var message = await Wire.ReadAsync<TMessage>(Frame(old.ToJsonString()), Ct);
            var s = new MemoryStream();
            await Wire.WriteAsync(s, message!, Ct);
            AssertContains(old, JsonNode.Parse(s.ToArray().AsSpan(4)));
        }

        static void AssertContains(JsonNode? old, JsonNode? now)
        {
            if (old is JsonObject fields) foreach (var (name, value) in fields) { Assert.True(now!.AsObject().ContainsKey(name), name); AssertContains(value, now[name]); }
            else if (old is JsonArray items) { Assert.Equal(items.Count, now!.AsArray().Count); for (var i = 0; i < items.Count; i++) AssertContains(items[i], now[i]); }
            else Assert.True(JsonNode.DeepEquals(old, now), $"{old} → {now}");
        }
    }

    [Fact]
    public async Task 訊息中途斷線視為中斷()
    {
        var s = new MemoryStream([10, 0, 0, 0, 1, 2]);
        Assert.Null(await Wire.ReadAsync<ClientMessage>(s, Ct));
    }
}
