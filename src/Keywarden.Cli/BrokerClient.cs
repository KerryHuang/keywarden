using System.Collections;
using System.Globalization;
using System.IO.Pipes;
using Keywarden.Core;
using Keywarden.Core.Broker;

namespace Keywarden.Cli;

static class BrokerClient
{
    const int ConnectMilliseconds = 2000;

    /// <summary>和 keywarden 用同一個語言設定；讀不到時跟隨系統。</summary>
    public static void UseLanguageSetting() => Lang.Use(new SettingsStore(AppPaths.Default.Settings).Current.Language, CultureInfo.CurrentUICulture);

    /// <summary>送出一個要求，途中的輸出交給 <paramref name="output"/>，回傳最後一則回應。取消時斷線，由 keywarden 結束目標程式。</summary>
    public static async Task<ServerMessage> SendAsync(ClientMessage message, Func<Output, Task> output, CancellationToken cancel)
    {
        // CurrentUserOnly 也會驗證伺服端屬於同一使用者，避免被別人冒名
        await using var pipe = new NamedPipeClientStream(".", Wire.PipeName(AppPaths.Default.Directory), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { await pipe.ConnectAsync(ConnectMilliseconds, cancel); }
        catch (Exception e) when (e is TimeoutException or IOException) { return new Failed(BrokerError.NotRunning, T("keywarden 沒有執行，請先開啟")); }
        catch (UnauthorizedAccessException) { return new Failed(BrokerError.NotRunning, T("keywarden 由其他使用者或不同權限執行，無法連線")); }
        try
        {
            await Wire.WriteAsync(pipe, message, cancel);
            while (await Wire.ReadAsync<ServerMessage>(pipe, cancel) is { } reply)
            {
                if (reply is not Output part) return reply;
                await output(part);
            }
        }
        catch (InvalidDataException e) { return new Failed(BrokerError.Invalid, T("{0}，kw 與 keywarden 的版本可能不同", e.Message)); }
        catch (IOException) when (!pipe.IsConnected) { }
        return new Failed(BrokerError.NotRunning, T("keywarden 中途結束，連線已中斷"));
    }

    public static RunCommand Command(string credential, string executable, string[] arguments, string workingDirectory, Dictionary<string, string> variables, string source) =>
        new(credential, executable, arguments, workingDirectory, variables,
            Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string?)e.Value ?? ""), source);
}
