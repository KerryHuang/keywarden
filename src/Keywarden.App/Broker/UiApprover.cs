using Keywarden.App.Views;

namespace Keywarden.App.Broker;

/// <param name="showMain">顯示主視窗，並在解鎖畫面說明原因。</param>
sealed class UiApprover(VaultController vault, Action<string> showMain, TimeProvider time) : IApprover
{
    static readonly TimeSpan UnlockWithin = TimeSpan.FromMinutes(2);

    public Task<ApprovalAnswer> AskAsync(ApprovalRequest request, CancellationToken cancel) => new ApprovalWindow(request, time).AskAsync(cancel);

    public async Task<bool> RequestUnlockAsync(string source, CancellationToken cancel)
    {
        var unlocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check() { if (vault.State == VaultState.Unlocked) unlocked.TrySetResult(); }
        vault.StateChanged += Check;
        try
        {
            showMain($"「{ApprovalWindow.Visible(source)}」（自報，未驗證）要求使用帳密。解鎖後會再請你核准。");
            await unlocked.Task.WaitAsync(UnlockWithin, time, cancel);
            return true;
        }
        catch (TimeoutException) { return false; }
        finally { vault.StateChanged -= Check; }
    }
}
