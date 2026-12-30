using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Keywarden.App.Broker;
using Keywarden.Core;

namespace Keywarden.App.Views;

/// <summary>顯示實際會執行的內容，請使用者決定。關閉視窗等於拒絕。</summary>
public sealed partial class ApprovalWindow : Window
{
    static readonly TimeSpan AllowAfter = TimeSpan.FromSeconds(1), AnswerWithin = TimeSpan.FromMinutes(2);
    readonly TaskCompletionSource<ApprovalAnswer> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TimeProvider _time;

    public ApprovalWindow(ApprovalRequest request, TimeProvider time)
    {
        _time = time;
        InitializeComponent();
        var use = request.Use;
        SourceText.Text = T("{0}（自報，未驗證）", Describe.Source(request.Source));
        CredentialText.Text = Describe.Credential(use, EnvironmentNames.Full(use.Environment, request.Environments));
        HostText.Text = Visible(use.Host);
        ExecutableText.Text = Visible(use.Executable);
        ArgumentsText.Text = string.Join(" ", use.Arguments.Select(Argument));
        DirectoryText.Text = Visible(use.WorkingDirectory);
        VariablesText.Text = string.Join("\n", use.Variables.Select(v => $"{Visible(v.Key)} ← {FieldName(v.Value)}"));
        HourButton.IsVisible = request.CanRemember;
        Closed += (_, _) => _answer.TrySetResult(ApprovalAnswer.Deny);
    }

    public async Task<ApprovalAnswer> AskAsync(CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        Show();
        Activate();
        DenyButton.Focus();
        using var allow = _time.CreateTimer(_ => Dispatcher.UIThread.Post(() => OnceButton.IsEnabled = HourButton.IsEnabled = true), null, AllowAfter, Timeout.InfiniteTimeSpan);
        using var expire = _time.CreateTimer(_ => Dispatcher.UIThread.Post(() => Answer(ApprovalAnswer.TimedOut)), null, AnswerWithin, Timeout.InfiniteTimeSpan);
        using var stop = cancel.Register(() => { _answer.TrySetCanceled(cancel); Dispatcher.UIThread.Post(Close); });
        return await _answer.Task;
    }

    void Answer(ApprovalAnswer answer)
    {
        _answer.TrySetResult(answer);
        Close();
    }

    void OnDeny(object? sender, RoutedEventArgs e) => Answer(ApprovalAnswer.Deny);
    void OnOnce(object? sender, RoutedEventArgs e) => Answer(ApprovalAnswer.Once);
    void OnHour(object? sender, RoutedEventArgs e) => Answer(ApprovalAnswer.Hour);

    internal static string FieldName(string field) => field switch { "host" => T("主機"), "account" => T("帳號"), _ => T("密碼") };

    /// <summary>空白參數與含空白的參數加引號，看得出參數的分界。</summary>
    internal static string Argument(string argument) =>
        argument.Length == 0 || argument.AsSpan().ContainsAny(' ', '"') ? $"\"{Visible(argument).Replace("\"", "\\\"")}\"" : Visible(argument);

    /// <summary>換行、控制字元、改變文字方向或看不見的字元，換成看得見的代碼，避免畫面與實際內容不同。</summary>
    internal static string Visible(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            var hidden = rune.Value != ' ' && Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned
                || (rune.Value != ' ' && Rune.GetUnicodeCategory(rune) == UnicodeCategory.SpaceSeparator);
            if (hidden) result.Append($"⟨U+{rune.Value:X4}⟩"); else result.Append(rune.ToString());
        }
        return result.ToString();
    }
}
