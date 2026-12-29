using System.Buffers.Binary;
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
        var s = new MemoryStream();
        var body = System.Text.Encoding.UTF8.GetBytes(json);
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        s.Write(header); s.Write(body); s.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => Wire.ReadAsync<ClientMessage>(s, Ct));
    }

    [Fact]
    public async Task 訊息中途斷線視為中斷()
    {
        var s = new MemoryStream([10, 0, 0, 0, 1, 2]);
        Assert.Null(await Wire.ReadAsync<ClientMessage>(s, Ct));
    }
}
