using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace Keywarden.Core.Keys;

/// <summary>
/// Windows Hello 的 KeyCredentialManager：RSA 2048，有 TPM 時由 TPM 保護，每次簽章都要驗證本人。
/// 簽章是 PKCS#1 v1.5，同樣的輸入每次相同，所以能用來導出固定的秘密。
/// 直接呼叫 WinRT 的二進位介面，不必為了三個方法多帶 25 MB 的套件，也讓同一份專案能在 Mac 建置。
/// </summary>
[SupportedOSPlatform("windows")]
sealed unsafe partial class WindowsHelloKey(string name) : IUserKey
{
    // 方法位置與介面 ID 來自 Windows.Security.winmd；前 6 個是 IInspectable
    static readonly Guid ManagerId = new("6aac468b-0ef1-4ce0-8290-4106da6a63b5"), BufferId = new("320b7e22-3cb0-4cdf-8663-1d28910065eb"), AsyncInfoId = new("00000036-0000-0000-c000-000000000046");
    const int IsSupported = 6, RequestCreate = 8, Open = 9, DeleteKey = 10; // IKeyCredentialManagerStatics
    const int RetrievePublicKey = 7, RequestSign = 9; // IKeyCredential
    const int ResultValue = 6, ResultStatus = 7; // IKeyCredentialRetrievalResult、IKeyCredentialOperationResult
    const int CreateFromByteArray = 9, CopyToByteArray = 10; // ICryptographicBufferStatics
    const int GetResults = 8, AsyncStatus = 7, AsyncCancel = 9; // IAsyncOperation、IAsyncInfo
    const int Success = 0, NotFound = 2, UserCanceled = 3, UserPrefersPassword = 4; // KeyCredentialStatus
    const int StateSize = 32, RemoteSession = 0x1000, Poll = 30;

    // 系統呼叫需要 MTA；整個程式留著一份，不必管目前在哪個執行緒
    static readonly nint Mta = CoIncrementMTAUsage(out var cookie) >= 0 ? cookie : 0;

    static readonly Lock Prompting = new(); // 同時只有一個驗證視窗

    public string Platform => "windows";

    public UserKeyStatus Status()
    {
        if (GetSystemMetrics(RemoteSession) != 0) return UserKeyStatus.Unavailable;
        try
        {
            using var manager = Factory("Windows.Security.Credentials.KeyCredentialManager", ManagerId);
            using var operation = manager.Get(IsSupported);
            Wait(operation, CancellationToken.None, false);
            byte supported;
            Check(((delegate* unmanaged<void*, byte*, int>)operation[GetResults])(operation.Pointer, &supported));
            return supported != 0 ? UserKeyStatus.Available : UserKeyStatus.None;
        }
        catch (UserKeyException) { return UserKeyStatus.Unavailable; }
    }

    public UserKeySecret Create(string reason, CancellationToken cancel) { lock (Prompting) return CreateOne(cancel); }

    UserKeySecret CreateOne(CancellationToken cancel)
    {
        CheckReady(cancel);
        using var manager = Factory("Windows.Security.Credentials.KeyCredentialManager", ManagerId);
        const int replaceExisting = 0;
        using var text = new HString(name);
        void* created;
        Check(((delegate* unmanaged<void*, nint, int, void**, int>)manager[RequestCreate])(manager.Pointer, text.Handle, replaceExisting, &created));
        using (var operation = new Com(created))
        using (var result = Finish(operation, cancel))
        using (var credential = Credential(result))
        {
            var state = RandomNumberGenerator.GetBytes(StateSize);
            using var rsa = RSA.Create();
            using var publicKey = credential.Get(RetrievePublicKey);
            var signature = Sign(credential, state, cancel);
            try
            {
                rsa.ImportSubjectPublicKeyInfo(Bytes(publicKey), out _);
                // 別種格式每次簽章都不同，之後會算不出同一個秘密
                if (!rsa.VerifyData(state, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) throw new UserKeyException(UserKeyError.Unavailable);
                return new(state, UserKeys.ToSecret(signature));
            }
            catch (CryptographicException) { throw new UserKeyException(UserKeyError.Unavailable); }
            finally { CryptographicOperations.ZeroMemory(signature); }
        }
    }

    public byte[] Derive(byte[] state, string reason, CancellationToken cancel) { lock (Prompting) return DeriveOne(state, cancel); }

    byte[] DeriveOne(byte[] state, CancellationToken cancel)
    {
        CheckReady(cancel);
        if (state.Length != StateSize) throw new UserKeyException(UserKeyError.Lost);
        using var manager = Factory("Windows.Security.Credentials.KeyCredentialManager", ManagerId);
        using var operation = OnName(manager, Open);
        using var result = Finish(operation, cancel);
        using var credential = Credential(result);
        return UserKeys.ToSecret(Sign(credential, state, cancel));
    }

    public void Delete()
    {
        try
        {
            using var manager = Factory("Windows.Security.Credentials.KeyCredentialManager", ManagerId);
            using var operation = OnName(manager, DeleteKey);
            Wait(operation, CancellationToken.None, false);
        }
        catch (UserKeyException) { /* 本來就沒有；真的刪不掉也只剩一把沒有用途的金鑰 */ }
    }

    static void CheckReady(CancellationToken cancel)
    {
        if (cancel.IsCancellationRequested) throw new UserKeyException(UserKeyError.Canceled);
        if (GetSystemMetrics(RemoteSession) != 0) throw new UserKeyException(UserKeyError.Unavailable);
    }

    Com OnName(Com manager, int method)
    {
        using var text = new HString(name);
        void* operation;
        Check(((delegate* unmanaged<void*, nint, void**, int>)manager[method])(manager.Pointer, text.Handle, &operation));
        return new(operation);
    }

    static byte[] Sign(Com credential, byte[] data, CancellationToken cancel)
    {
        using var buffers = Factory("Windows.Security.Cryptography.CryptographicBuffer", BufferId);
        void* input, signing;
        fixed (byte* p = data) Check(((delegate* unmanaged<void*, int, byte*, void**, int>)buffers[CreateFromByteArray])(buffers.Pointer, data.Length, p, &input));
        using var buffer = new Com(input);
        Check(((delegate* unmanaged<void*, void*, void**, int>)credential[RequestSign])(credential.Pointer, buffer.Pointer, &signing));
        using var operation = new Com(signing);
        using var result = Finish(operation, cancel);
        CheckStatus(result);
        using var signature = result.Get(ResultValue);
        return Bytes(signature);
    }

    static Com Credential(Com result)
    {
        CheckStatus(result);
        return result.Get(ResultValue);
    }

    static void CheckStatus(Com result)
    {
        int status;
        Check(((delegate* unmanaged<void*, int*, int>)result[ResultStatus])(result.Pointer, &status));
        if (status != Success) throw new UserKeyException(status switch
        {
            NotFound => UserKeyError.Lost,
            UserCanceled or UserPrefersPassword => UserKeyError.Canceled,
            _ => UserKeyError.Unavailable,
        });
    }

    static byte[] Bytes(Com buffer)
    {
        using var buffers = Factory("Windows.Security.Cryptography.CryptographicBuffer", BufferId);
        int length;
        byte* value;
        Check(((delegate* unmanaged<void*, void*, int*, byte**, int>)buffers[CopyToByteArray])(buffers.Pointer, buffer.Pointer, &length, &value));
        try { return new ReadOnlySpan<byte>(value, length).ToArray(); }
        finally
        {
            CryptographicOperations.ZeroMemory(new(value, length));
            Marshal.FreeCoTaskMem((nint)value);
        }
    }

    static Com Finish(Com operation, CancellationToken cancel)
    {
        Wait(operation, cancel, true);
        return operation.Get(GetResults);
    }

    /// <param name="prompts">會跳出驗證視窗。取消後系統不會關掉它，也不讓別的程式關，所以等使用者關閉才返回，免得又開一個。</param>
    static void Wait(Com operation, CancellationToken cancel, bool prompts)
    {
        const int started = 0, completed = 1, canceled = 2;
        using var info = operation.As(AsyncInfoId);
        var others = Dialog(); // 別的程式正在驗證
        nint window = 0;
        var asked = false;
        while (true)
        {
            int status;
            Check(((delegate* unmanaged<void*, int*, int>)info[AsyncStatus])(info.Pointer, &status));
            if (status != started && cancel.IsCancellationRequested) break;
            if (status == completed) return;
            if (status == canceled) throw new UserKeyException(UserKeyError.Canceled);
            if (status != started) throw new UserKeyException(UserKeyError.Unavailable);
            if (prompts && window == 0 && Dialog() is not 0 and var found && found != others)
            {
                window = found;
                SetForegroundWindow(window); // 有時開在其他視窗後面
            }
            if (asked) Thread.Sleep(Poll);
            else if (cancel.WaitHandle.WaitOne(Poll))
            {
                _ = ((delegate* unmanaged<void*, int>)info[AsyncCancel])(info.Pointer);
                asked = true;
            }
        }
        // 剛開始就取消的話，視窗可能晚一點才出現
        for (var i = 0; prompts && window == 0 && i < 30; i++)
        {
            Thread.Sleep(Poll);
            if (Dialog() is not 0 and var late && late != others) window = late;
        }
        while (window != 0 && IsWindowVisible(window) != 0) Thread.Sleep(Poll);
        throw new UserKeyException(UserKeyError.Canceled);
    }

    static nint Dialog() => FindWindowW("Credential Dialog Xaml Host", null);

    static Com Factory(string type, Guid id)
    {
        _ = Mta;
        using var text = new HString(type);
        Check(RoGetActivationFactory(text.Handle, id, out var factory));
        return new(factory);
    }

    static void Check(int result) { if (result < 0) throw new UserKeyException(UserKeyError.Unavailable); }

    /// <summary>一個 COM 指標；以索引取得方法。</summary>
    sealed class Com(void* pointer) : IDisposable
    {
        public void* Pointer { get; private set; } = pointer is null ? throw new UserKeyException(UserKeyError.Unavailable) : pointer;
        public void* this[int method] => (*(void***)Pointer)[method];

        /// <summary>呼叫只有一個輸出參數的方法。</summary>
        public Com Get(int method)
        {
            void* value;
            Check(((delegate* unmanaged<void*, void**, int>)this[method])(Pointer, &value));
            return new(value);
        }

        public Com As(Guid id)
        {
            void* value;
            Check(((delegate* unmanaged<void*, Guid*, void**, int>)this[0])(Pointer, &id, &value));
            return new(value);
        }

        public void Dispose()
        {
            if (Pointer is null) return;
            ((delegate* unmanaged<void*, uint>)this[2])(Pointer);
            Pointer = null;
        }
    }

    sealed class HString : IDisposable
    {
        public nint Handle { get; }
        public HString(string text) { Check(WindowsCreateString(text, text.Length, out var handle)); Handle = handle; }
        public void Dispose() => WindowsDeleteString(Handle);
    }

    [LibraryImport("combase")] private static partial int CoIncrementMTAUsage(out nint cookie);
    [LibraryImport("combase")] private static partial int RoGetActivationFactory(nint type, in Guid id, out void* factory);
    [LibraryImport("combase", StringMarshalling = StringMarshalling.Utf16)] private static partial int WindowsCreateString(string text, int length, out nint handle);
    [LibraryImport("combase")] private static partial int WindowsDeleteString(nint handle);
    [LibraryImport("user32")] private static partial int GetSystemMetrics(int index);
    [LibraryImport("user32", StringMarshalling = StringMarshalling.Utf16)] private static partial nint FindWindowW(string type, string? title);
    [LibraryImport("user32")] private static partial int SetForegroundWindow(nint window);
    [LibraryImport("user32")] private static partial int IsWindowVisible(nint window);
}
