using System.Text;
using Keywarden.Cli;
using Keywarden.Core.Broker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

const int UsageError = 2, Interrupted = 130;

BrokerClient.UseLanguageSetting();
Invocation invocation;
try { invocation = CommandLine.Parse(args); }
catch (UsageException e)
{
    Write(true, $"kw: {e.Message}\n\n{CommandLine.Usage}");
    return UsageError;
}

using var stop = new CancellationTokenSource();
switch (invocation)
{
    case HelpInvocation:
        Write(false, CommandLine.Usage);
        return 0;

    case McpInvocation:
        var builder = Host.CreateEmptyApplicationBuilder(null);
        // stdout 專供協定使用，不能有任何記錄輸出
        builder.Logging.ClearProviders();
        builder.Services.AddMcpServer(o => o.ServerInfo = new() { Name = "keywarden", Version = typeof(CommandLine).Assembly.GetName().Version!.ToString(3) })
            .WithStdioServerTransport().WithTools<McpTools>();
        await builder.Build().RunAsync();
        return 0;

    case ListInvocation list:
        CancelOnInterrupt();
        return Finish(await Send(new ListCredentials(list.Environment)));

    case RunInvocation run:
        CancelOnInterrupt();
        return Finish(await Send(BrokerClient.Command(run.Credential, run.Executable, run.Arguments, Environment.CurrentDirectory, run.Variables, "kw")));

    default: throw new InvalidOperationException();
}

void CancelOnInterrupt() => Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };

async Task<ServerMessage?> Send(ClientMessage message)
{
    await using var stdout = Console.OpenStandardOutput();
    await using var stderr = Console.OpenStandardError();
    try
    {
        return await BrokerClient.SendAsync(message, async part =>
        {
            var target = part.Error ? stderr : stdout;
            await target.WriteAsync(part.Data);
            await target.FlushAsync();
        }, stop.Token);
    }
    catch (OperationCanceledException) { return null; }
    catch (IOException) { return null; } // 接收輸出的一方已關閉，例如 kw run … | head
}

static int Finish(ServerMessage? reply)
{
    switch (reply)
    {
        case Exited exited: return exited.Code;
        case CredentialList list: Write(false, Listing.Format(list.Items)); return 0;
        case Failed failed: Write(true, $"kw: {failed.Message}"); return (int)failed.Error;
        default: return Interrupted;
    }
}

// 導向檔案或管線時固定用 UTF-8；直接顯示在主控台時用主控台自己的編碼，不改使用者的設定
static void Write(bool error, string text)
{
    if (!(error ? Console.IsErrorRedirected : Console.IsOutputRedirected)) { (error ? Console.Error : Console.Out).WriteLine(text); return; }
    using var stream = error ? Console.OpenStandardError() : Console.OpenStandardOutput();
    stream.Write(Encoding.UTF8.GetBytes(text + "\n"));
}
