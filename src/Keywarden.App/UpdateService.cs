using Keywarden.App.Broker;
using Keywarden.Core.Update;

namespace Keywarden.App;

/// <summary>
/// 定時檢查並下載新版，使用者按了才安裝。所有成員都在 UI 執行緒呼叫。
/// </summary>
/// <param name="installer">不是安裝版時為 null，這時不連網。</param>
/// <param name="post">把計時器的回呼送回 UI 執行緒。</param>
public sealed class UpdateService : IDisposable
{
    static readonly TimeSpan First = TimeSpan.FromMinutes(1), Every = TimeSpan.FromHours(6);

    readonly Updater _updater;
    readonly UpdateInstaller? _installer;
    readonly BrokerService _broker;
    readonly TimeProvider _time;
    readonly CancellationTokenSource _stop = new();
    readonly ITimer? _timer;
    DateTimeOffset _next;
    Task<UpdateCheck>? _check;

    public UpdateService(Updater updater, UpdateInstaller? installer, BrokerService broker, Version current, TimeProvider time, Action<Action>? post = null)
    {
        (_updater, _installer, _broker, Current, _time) = (updater, installer, broker, current, time);
        if (installer is null) return;
        _next = time.GetUtcNow() + First;
        // 每分鐘看一次時鐘，電腦睡眠喚醒後才會很快補查
        _timer = time.CreateTimer(_ => (post ?? (a => a()))(CheckIfDue), null, First, First);
    }

    public Version Current { get; }
    public bool Available => _installer is not null;
    public bool Checking => _check is not null;
    /// <summary>下載進度；沒在下載時為 null。</summary>
    public DownloadProgress? Progress { get; private set; }
    /// <summary>上次檢查或下載沒有成功；先前備妥的版本可能還在。</summary>
    public bool LastCheckFailed { get; private set; }
    /// <summary>已下載、等使用者安裝的新版。</summary>
    public Ready? Ready { get; private set; }
    /// <summary>正在安裝，程式即將結束。</summary>
    public bool Installing { get; private set; }
    /// <summary>上次按下更新時不能安裝的原因。</summary>
    public string? Problem { get; private set; }

    /// <summary>由主視窗指定；有未完成的編輯時回傳原因。</summary>
    public Func<string?>? Unsaved { get; set; }

    public event Action? Changed;
    public event Action? ProgressChanged;
    /// <summary>安裝程式已啟動，正在等這個程式結束。</summary>
    public event Action? ExitRequested;

    void CheckIfDue()
    {
        if (Installing || _time.GetUtcNow() < _next) return;
        _next = _time.GetUtcNow() + Every;
        _ = CheckAsync();
    }

    /// <summary>已有檢查在執行時等同一個結果。</summary>
    public async Task<UpdateCheck> CheckAsync()
    {
        // 雜湊與寫檔不能佔住 UI 執行緒
        if (_check is null)
        {
            var progress = new Progress<DownloadProgress>(OnProgress); // 回到目前的 UI 執行緒
            _check = Task.Run(() => _updater.CheckAsync(_stop.Token, progress));
        }
        var check = _check;
        try
        {
            var result = await check;
            if (_check != check) return result; // 另一個等待的人已經處理
            LastCheckFailed = result is CheckFailed;
            // 失敗時保留先前備妥的新版，安裝前還會再驗證
            if (result is not CheckFailed) (Ready, Problem) = (result as Ready, null);
            return result;
        }
        catch (OperationCanceledException) { return new CheckFailed(""); } // 程式正在結束
        finally
        {
            if (_check == check)
            {
                (_check, Progress) = (null, null);
                if (!_stop.IsCancellationRequested) Changed?.Invoke();
            }
        }
    }

    void OnProgress(DownloadProgress progress)
    {
        if (_check is null || _stop.IsCancellationRequested) return; // 已結束
        Progress = progress;
        ProgressChanged?.Invoke();
    }

    /// <returns>不能安裝的原因；已開始安裝時為 null。</returns>
    public async Task<string?> InstallAsync()
    {
        if (Ready is not { } update || _installer is null || Installing) return null;
        Problem = Unsaved?.Invoke() ?? (_broker.TryPause() ? null : T("有程式正在使用帳密或等待核准，請等它結束再更新"));
        if (Problem is null)
        {
            Installing = true;
            Changed?.Invoke(); // 主視窗停用，安裝期間不會再有新的編輯
            if (!await Task.Run(() => _updater.VerifyAsync(update))) (Ready, Problem) = (null, T("安裝檔已變更，沒有安裝。請到設定頁重新檢查更新"));
            else if (!await Task.Run(() => _installer.Start(update.Path))) Problem = T("無法啟動安裝程式，仍使用目前的版本");
            if (Problem is null) { ExitRequested?.Invoke(); return null; }
            Installing = false;
            _broker.Resume();
        }
        Changed?.Invoke();
        return Problem;
    }

    /// <summary>更新後由安裝程式重開時，說明結果；一般啟動為 null。</summary>
    public static string? Describe(IReadOnlyList<string> args, Version current)
    {
        const string updated = "--updated=";
        if (args.Contains(updated + current.ToString(3))) return T("已更新到 {0}", current.ToString(3));
        return args.Any(a => a == "--update-failed" || a.StartsWith(updated, StringComparison.Ordinal)) ? T("更新沒有成功，仍是 {0}。可以稍後再試，或到 GitHub 下載安裝檔", current.ToString(3)) : null;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _timer?.Dispose();
    }
}
