using Keywarden.Cli;

namespace Keywarden.Tests;

public sealed class CommandLineTests
{
    static Invocation Parse(string line) => CommandLine.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries));

    [Fact]
    public void 解析list與mcp()
    {
        Assert.Equal(new ListInvocation(null), Parse("list"));
        Assert.Equal(new ListInvocation("Staging"), Parse("list --env Staging"));
        Assert.IsType<McpInvocation>(Parse("mcp"));
    }

    [Theory, InlineData("--help"), InlineData("-h"), InlineData("help"), InlineData("")]
    public void 說明(string line) => Assert.IsType<HelpInvocation>(Parse(line));

    [Fact]
    public void 解析run預設放入三個變數()
    {
        var run = Assert.IsType<RunInvocation>(Parse("run DB/Staging -- dotnet run --set x=y -- z"));
        Assert.Equal(("DB/Staging", "dotnet"), (run.Credential, run.Executable));
        Assert.Equal(["run", "--set", "x=y", "--", "z"], run.Arguments);
        Assert.Equal(new Dictionary<string, string> { ["KW_HOST"] = "host", ["KW_ACCOUNT"] = "account", ["KW_PASSWORD"] = "password" }, run.Variables);
    }

    [Fact]
    public void 有set時只放入指定變數()
    {
        var run = Assert.IsType<RunInvocation>(Parse("run k7m2 --set U=account --set P=password -- tool"));
        Assert.Equal(new Dictionary<string, string> { ["U"] = "account", ["P"] = "password" }, run.Variables);
        Assert.Empty(run.Arguments);
    }

    [Theory]
    [InlineData("run DB/Staging dotnet run", "--")]
    [InlineData("run DB/Staging --", "程式")]
    [InlineData("run -- tool", "帳密")]
    [InlineData("run DB/Staging --set P=secret -- tool", "host、account、password")]
    [InlineData("run DB/Staging --set P -- tool", "變數=欄位")]
    [InlineData("run DB/Staging --set =password -- tool", "變數=欄位")]
    [InlineData("run DB/Staging --set P=password --set P=host -- tool", "重複")]
    [InlineData("list --env", "--env")]
    [InlineData("list extra", "extra")]
    [InlineData("mcp extra", "extra")]
    [InlineData("other", "other")]
    public void 用法錯誤時說明原因(string line, string expected) => Assert.Contains(expected, Assert.Throws<UsageException>(() => Parse(line)).Message);
}
