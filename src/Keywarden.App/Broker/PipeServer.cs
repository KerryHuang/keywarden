using System.Collections.Concurrent;
using System.IO.Pipes;
using Keywarden.Core.Broker;

namespace Keywarden.App.Broker;

/// <summary>只接受同一使用者的連線；每條連線一個要求，對方離開時取消處理。</summary>
public sealed class PipeServer(string name, Func<ClientMessage, Func<ServerMessage, Task>, CancellationToken, Task> handle) : IAsyncDisposable
{
    static readonly TimeSpan RequestTime = TimeSpan.FromSeconds(10), CloseTime = TimeSpan.FromSeconds(5), RetryDelay = TimeSpan.FromSeconds(1);
    readonly CancellationTokenSource _stop = new();
    readonly ConcurrentDictionary<Task, byte> _connections = [];
    Task _accepting = Task.CompletedTask;

    public void Start() => _accepting = Task.Run(AcceptAsync);

    async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                if (pipe is not null) await pipe.DisposeAsync();
                // 名稱被占用或連線者不是同一使用者；稍等再試，不能空轉
                try { await Task.Delay(RetryDelay, _stop.Token); } catch (OperationCanceledException) { }
                continue;
            }
            var connection = ServeAsync(pipe);
            _connections[connection] = 0;
            _ = connection.ContinueWith(t => _connections.TryRemove(t, out _), TaskScheduler.Default);
        }
    }

    async Task ServeAsync(NamedPipeServerStream pipe)
    {
        await using var _ = pipe;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        Task Send(ServerMessage message) => Wire.WriteAsync(pipe, message, stop.Token);
        try
        {
            ClientMessage? request;
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
            {
                limit.CancelAfter(RequestTime);
                try { request = await Wire.ReadAsync<ClientMessage>(pipe, limit.Token); }
                catch (InvalidDataException) { await Send(new Failed(BrokerError.Invalid, T("看不懂這個要求，kw 與 keywarden 的版本可能不同"))); request = null; }
            }
            var gone = WatchAsync(pipe, stop);
            if (request is not null)
                try { await handle(request, Send, stop.Token); }
                // 一個有問題的要求不能讓整個程式結束；訊息只放類型，避免帶出內容
                catch (Exception e) when (e is not (OperationCanceledException or IOException)) { await Send(new Failed(BrokerError.Invalid, T("處理要求時發生錯誤（{0}）", e.GetType().Name))); }
            // 等對方讀完最後一則訊息自己離開，太早關閉會遺失輸出
            await gone.WaitAsync(CloseTime, _stop.Token);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or TimeoutException or ObjectDisposedException) { /* 對方已離開 */ }
        finally { await stop.CancelAsync(); }
    }

    /// <summary>協定中呼叫端只送一則訊息，所以再讀到任何結果都代表它已離開。</summary>
    static async Task WatchAsync(Stream pipe, CancellationTokenSource stop)
    {
        try { _ = await pipe.ReadAsync(new byte[1], stop.Token); }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
        try { await stop.CancelAsync(); } catch (ObjectDisposedException) { }
    }

    /// <summary>停止接受連線，並等進行中的要求結束它啟動的程式。</summary>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        try { await Task.WhenAll([_accepting, .. _connections.Keys]).WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (TimeoutException) { }
    }
}
