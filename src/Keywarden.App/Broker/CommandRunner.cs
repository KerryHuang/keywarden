using System.Buffers;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Keywarden.Core.Broker;

namespace Keywarden.App.Broker;

/// <summary>要求的指令不能執行；訊息會送回呼叫端。</summary>
public sealed class CommandException(string message) : Exception(message);

public static class CommandRunner
{
    /// <summary>程式結束後，背景子程序仍握著輸出時，這麼久沒有新內容就不再等。</summary>
    static readonly TimeSpan DrainTime = TimeSpan.FromSeconds(1.5);
    const int MaxArguments = 30_000; // Windows 的指令列上限約 32K 字元；也避免核准畫面無法顯示
    static readonly string[] WindowsExtensions = [".exe", ".com", ".cmd", ".bat"];
    /// <summary>Windows 命令列工具常用系統編碼（例如 cp950）輸出，也要能遮蔽。</summary>
    static readonly Encoding[] SystemEncodings = !OperatingSystem.IsWindows() ? [] :
        [.. new[] { CultureInfo.CurrentCulture.TextInfo.OEMCodePage, CultureInfo.CurrentCulture.TextInfo.ANSICodePage }.Distinct()
            .Select(p => CodePagesEncodingProvider.Instance.GetEncoding(p)).OfType<Encoding>()];
    // cmd.exe 會再解析一次參數，這些字元會讓實際執行內容與核准畫面不同
    static readonly SearchValues<char> BatchUnsafe = SearchValues.Create("\"%&|<>^!\r\n");

    /// <summary>
    /// 解析成絕對路徑，核准畫面顯示的就是之後啟動的檔案。只寫名稱時只找呼叫端的 PATH，不找工作目錄。
    /// </summary>
    public static string Resolve(string executable, string workingDirectory, IReadOnlyDictionary<string, string> environment)
    {
        if (!Path.IsPathFullyQualified(workingDirectory) || !Directory.Exists(workingDirectory)) throw new CommandException(T("工作目錄不存在：{0}", workingDirectory));
        if (executable.Length == 0 || executable.Contains('\0')) throw new CommandException(T("沒有指定要執行的程式"));
        var hasPath = executable.Contains('/') || (OperatingSystem.IsWindows() && executable.AsSpan().ContainsAny('\\', ':'));
        var directories = hasPath ? [""] : (Find(environment, "PATH") ?? "").Split(Path.PathSeparator).Select(d => d.Trim('"', ' ')).Where(d => d.Length > 0);
        foreach (var directory in directories)
            foreach (var name in Names(executable))
            {
                var path = Path.GetFullPath(Path.Combine(directory, name), workingDirectory);
                if (IsExecutable(path)) return path;
            }
        throw new CommandException(T("找不到可執行的程式：{0}", executable));
    }

    static IEnumerable<string> Names(string executable) =>
        !OperatingSystem.IsWindows() || WindowsExtensions.Contains(Path.GetExtension(executable), StringComparer.OrdinalIgnoreCase)
            ? [executable] : WindowsExtensions.Select(e => executable + e);

    static bool IsExecutable(string path) =>
        File.Exists(path) && (OperatingSystem.IsWindows() || (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0);

    static string? Find(IReadOnlyDictionary<string, string> environment, string name) =>
        environment.FirstOrDefault(v => v.Key.Equals(name, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)).Value;

    /// <summary>核准前先檢查，不讓使用者核准一個必定失敗的要求。</summary>
    public static void Check(UseRequest request)
    {
        foreach (var (name, field) in request.Variables)
        {
            if (name.Length == 0 || name.AsSpan().ContainsAny('=', '\0')) throw new CommandException(T("環境變數名稱不正確：{0}", name));
            Value(request, field, "");
        }
        if (request.Arguments.Sum(a => (long)a.Length) > MaxArguments) throw new CommandException(T("參數太長"));
        if (request.Arguments.Any(a => a.Contains('\0'))) throw new CommandException(T("參數含有不允許的字元"));
        if (Path.GetExtension(request.Executable).ToLowerInvariant() is ".cmd" or ".bat" && OperatingSystem.IsWindows()
            && request.Arguments.Append(request.Executable).Any(a => a.AsSpan().ContainsAny(BatchUnsafe)))
            throw new CommandException(T("批次檔的路徑與參數不能含有 \" % & | < > ^ ! 或換行，請改為直接執行程式"));
    }

    static string Value(UseRequest request, string field, string password) => field switch
    {
        "host" => request.Host,
        "account" => request.Account,
        "password" => password,
        _ => throw new CommandException(T("沒有「{0}」這個欄位，只能用 host、account、password", field)),
    };

    /// <param name="output">收到遮蔽後的輸出；第一個參數為 true 表示 stderr。一次只呼叫一個。拋錯會結束程序。</param>
    /// <returns>目標程式的結束碼。</returns>
    public static async Task<int> RunAsync(UseRequest request, string password, IReadOnlyDictionary<string, string> callerEnvironment, Func<bool, byte[], Task> output, CancellationToken cancel)
    {
        Check(request);
        using var process = Start(request, password, callerEnvironment);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        using var turn = new SemaphoreSlim(1);
        var finished = false;
        var sending = 0; // 正在送或排隊等著送的段數
        var lastActivity = Stopwatch.GetTimestamp();
        try
        {
            process.StandardInput.Close();
            var pumps = new[] { Pump(process.StandardOutput.BaseStream, false), Pump(process.StandardError.BaseStream, true) };
            // 輸出送不出去（呼叫端已離開）時，不必等程式自己結束
            var exited = process.WaitForExitAsync(stop.Token);
            while (!exited.IsCompleted)
            {
                var first = await Task.WhenAny([exited, .. pumps.Where(p => !p.IsCompletedSuccessfully)]);
                await first;
            }
            await exited;
            var drained = Task.WhenAll(pumps);
            Volatile.Write(ref lastActivity, Stopwatch.GetTimestamp());
            // 接收端很慢時內容還在送，不算閒置，否則會遺失輸出
            while (!drained.IsCompleted && (Volatile.Read(ref sending) > 0 || Stopwatch.GetElapsedTime(Volatile.Read(ref lastActivity)) < DrainTime))
                await Task.WhenAny(drained, Task.Delay(50, stop.Token));
            if (drained.IsCompleted) await drained;
            stop.Token.ThrowIfCancellationRequested();
            await turn.WaitAsync(stop.Token);
            finished = true;
            turn.Release();
            var code = process.ExitCode;
            await stop.CancelAsync(); // 讓還在等背景子程序的讀取儘早結束
            return code;
        }
        catch
        {
            finished = true;
            await stop.CancelAsync();
            try { process.Kill(true); } catch (Exception e) when (e is InvalidOperationException or Win32Exception or AggregateException) { /* 已結束 */ }
            throw;
        }

        async Task Pump(Stream stream, bool error)
        {
            var masker = new OutputMasker(password, SystemEncodings);
            var buffer = new byte[32 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer, stop.Token)) > 0) await Send(error, masker.Push(buffer.AsSpan(0, read)));
            await Send(error, masker.Finish());
        }

        async Task Send(bool error, byte[] data)
        {
            if (data.Length == 0 || finished) return;
            Interlocked.Increment(ref sending);
            try
            {
                await turn.WaitAsync(stop.Token);
                try { if (!finished) await output(error, data); }
                finally { turn.Release(); }
            }
            finally
            {
                Volatile.Write(ref lastActivity, Stopwatch.GetTimestamp());
                Interlocked.Decrement(ref sending);
            }
        }
    }

    static Process Start(UseRequest request, string password, IReadOnlyDictionary<string, string> callerEnvironment)
    {
        var info = new ProcessStartInfo(request.Executable, request.Arguments)
        {
            WorkingDirectory = request.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        try
        {
            info.Environment.Clear();
            foreach (var (name, value) in callerEnvironment) info.Environment[name] = value;
            foreach (var (name, field) in request.Variables) info.Environment[name] = Value(request, field, password);
            return Process.Start(info)!;
        }
        // 例外訊息可能帶出內容，只回報原因類別
        catch (Win32Exception e) { throw new CommandException(T("無法啟動 {0}（代碼 {1}）", request.Executable, e.NativeErrorCode)); }
        catch (ArgumentException) { throw new CommandException(T("環境變數的名稱或內容不正確")); }
    }
}
