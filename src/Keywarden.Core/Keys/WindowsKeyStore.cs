using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Keywarden.Core.Keys;

/// <summary>Windows 認證管理員的一般認證，只存在本機、不隨帳號漫遊。</summary>
[SupportedOSPlatform("windows")]
sealed unsafe partial class WindowsKeyStore(string service) : IKeyStore
{
    const int Generic = 1, PersistLocalMachine = 2, NotFound = 1168;

    [StructLayout(LayoutKind.Sequential)]
    struct Credential
    {
        public uint Flags, Type;
        public char* TargetName, Comment;
        public long LastWritten;
        public uint BlobSize;
        public byte* Blob;
        public uint Persist, AttributeCount;
        public void* Attributes;
        public char* TargetAlias, UserName;
    }

    public void Save(ReadOnlySpan<byte> key)
    {
        fixed (char* target = service, user = "keywarden")
        fixed (byte* blob = key)
        {
            var credential = new Credential { Type = Generic, TargetName = target, UserName = user, Blob = blob, BlobSize = (uint)key.Length, Persist = PersistLocalMachine };
            if (!CredWriteW(&credential, 0)) throw Error(T("無法寫入 Windows 認證管理員"));
        }
    }

    public byte[]? Load()
    {
        if (!CredReadW(service, Generic, 0, out var credential))
            return Marshal.GetLastPInvokeError() == NotFound ? null : throw Error(T("無法讀取 Windows 認證管理員"));
        try { return new ReadOnlySpan<byte>(credential->Blob, (int)credential->BlobSize).ToArray(); }
        finally { CredFree(credential); }
    }

    public void Delete()
    {
        if (!CredDeleteW(service, Generic, 0) && Marshal.GetLastPInvokeError() != NotFound) throw Error(T("無法刪除 Windows 認證管理員的項目"));
    }

    static KeyStoreException Error(string message) => new(message, Marshal.GetLastPInvokeError());

    [LibraryImport("advapi32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredWriteW(Credential* credential, uint flags);

    [LibraryImport("advapi32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredReadW(string target, uint type, uint flags, out Credential* credential);

    [LibraryImport("advapi32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredDeleteW(string target, uint type, uint flags);

    [LibraryImport("advapi32")]
    private static partial void CredFree(Credential* buffer);
}
