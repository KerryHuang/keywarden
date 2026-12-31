using Keywarden.App.Views;

namespace Keywarden.App.Broker;

/// <param name="showMain">顯示主視窗，並在解鎖畫面說明原因。</param>
/// <param name="screenLocked">電腦螢幕是否鎖定。</param>
sealed class UiApprover(VaultController vault, Action<string> showMain, TimeProvider time, Func<bool> screenLocked) : IApprover
{
    static readonly TimeSpan UnlockWithin = TimeSpan.FromMinutes(2);

    public Task<ApprovalAnswer> AskAsync(ApprovalRequest request, CancellationToken cancel) => new ApprovalWindow(request, time).AskAsync(cancel);

    public async Task<bool> RequestUnlockAsync(string? source, CancellationToken cancel)
    {
        // 沒有人在電腦前，驗證視窗只會留到使用者回來
        if (vault.HelloEnabled && screenLocked()) return false;
        var unlocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check() { if (vault.State == VaultState.Unlocked) unlocked.TrySetResult(); }
        vault.StateChanged += Check;
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        try
        {
            showMain(source is null ? T("有程式要求列出帳密的名稱。解鎖後才會提供，不含帳號與密碼。")
                : T("「{0}」（自報，未驗證）要求使用帳密。解鎖後，已授權的要求會直接執行，其餘會再請你核准。", Describe.Source(source)));
            var within = unlocked.Task.WaitAsync(UnlockWithin, time, cancel);
            if (vault.HelloEnabled && vault.AutoPrompt) _ = VerifyAsync(waiting.Token);
            await within;
            return true;
        }
        catch (TimeoutException) { return false; }
        finally
        {
            vault.StateChanged -= Check;
            waiting.Cancel(); // 這個要求不再等，沒有別人在等時驗證就作廢
        }
    }

    /// <summary>失敗的原因由解鎖畫面顯示；這裡繼續等，使用者可以改用主密碼。</summary>
    async Task VerifyAsync(CancellationToken cancel)
    {
        try { await vault.UnlockWithHelloAsync(false, cancel); }
        catch (Exception e) when (UserError.TryDescribe(e, out _)) { }
    }
}
