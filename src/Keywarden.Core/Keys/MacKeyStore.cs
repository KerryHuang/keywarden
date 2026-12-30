using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Keywarden.Core.Keys;

/// <summary>macOS 鑰匙圈的 generic password；未設同步屬性，不會進 iCloud。</summary>
[SupportedOSPlatform("macos")]
sealed unsafe partial class MacKeyStore(string service) : IKeyStore
{
    const string Security = "/System/Library/Frameworks/Security.framework/Security";
    const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    const int NotFound = -25300, Duplicate = -25299;
    const uint Utf8 = 0x08000100;

    static readonly nint SecurityLib = NativeLibrary.Load(Security), CoreLib = NativeLibrary.Load(CoreFoundation);

    static nint Constant(nint lib, string name) => Marshal.ReadIntPtr(NativeLibrary.GetExport(lib, name));
    static nint Sec(string name) => Constant(SecurityLib, name);

    public void Save(ReadOnlySpan<byte> key)
    {
        nint data;
        fixed (byte* p = key) data = CFDataCreate(0, p, key.Length);
        try
        {
            var status = WithQuery(q => SecItemAdd(q, 0), (Sec("kSecValueData"), data));
            if (status == Duplicate)
            {
                var update = Dictionary([(Sec("kSecValueData"), data)]);
                try { status = WithQuery(q => SecItemUpdate(q, update)); }
                finally { CFRelease(update); }
            }
            if (status != 0) throw new KeyStoreException(T("無法寫入 macOS 鑰匙圈"), status);
        }
        finally { CFRelease(data); }
    }

    public byte[]? Load()
    {
        nint result = 0;
        var status = WithQuery(q => SecItemCopyMatching(q, out result),
            (Sec("kSecReturnData"), Constant(CoreLib, "kCFBooleanTrue")), (Sec("kSecMatchLimit"), Sec("kSecMatchLimitOne")));
        if (status == NotFound) return null;
        if (status != 0 || result == 0) throw new KeyStoreException(T("無法讀取 macOS 鑰匙圈"), status);
        try { return new ReadOnlySpan<byte>(CFDataGetBytePtr(result), checked((int)CFDataGetLength(result))).ToArray(); }
        finally { CFRelease(result); }
    }

    public void Delete()
    {
        var status = WithQuery(SecItemDelete);
        if (status is not 0 and not NotFound) throw new KeyStoreException(T("無法刪除 macOS 鑰匙圈的項目"), status);
    }

    int WithQuery(Func<nint, int> action, params (nint Key, nint Value)[] extra)
    {
        nint name = CFStringCreateWithCString(0, service, Utf8), account = CFStringCreateWithCString(0, "keywarden", Utf8), query = 0;
        try
        {
            query = Dictionary([(Sec("kSecClass"), Sec("kSecClassGenericPassword")), (Sec("kSecAttrService"), name), (Sec("kSecAttrAccount"), account), .. extra]);
            return action(query);
        }
        finally
        {
            if (query != 0) CFRelease(query);
            CFRelease(account);
            CFRelease(name);
        }
    }

    static nint Dictionary((nint Key, nint Value)[] items)
    {
        nint[] keys = [.. items.Select(i => i.Key)], values = [.. items.Select(i => i.Value)];
        fixed (nint* k = keys, v = values)
            return CFDictionaryCreate(0, k, v, items.Length, NativeLibrary.GetExport(CoreLib, "kCFTypeDictionaryKeyCallBacks"), NativeLibrary.GetExport(CoreLib, "kCFTypeDictionaryValueCallBacks"));
    }

    [LibraryImport(Security)] private static partial int SecItemAdd(nint attributes, nint result);
    [LibraryImport(Security)] private static partial int SecItemUpdate(nint query, nint attributes);
    [LibraryImport(Security)] private static partial int SecItemCopyMatching(nint query, out nint result);
    [LibraryImport(Security)] private static partial int SecItemDelete(nint query);
    [LibraryImport(CoreFoundation)] private static partial nint CFDataCreate(nint allocator, byte* bytes, nint length);
    [LibraryImport(CoreFoundation)] private static partial byte* CFDataGetBytePtr(nint data);
    [LibraryImport(CoreFoundation)] private static partial nint CFDataGetLength(nint data);
    [LibraryImport(CoreFoundation, StringMarshalling = StringMarshalling.Utf8)] private static partial nint CFStringCreateWithCString(nint allocator, string text, uint encoding);
    [LibraryImport(CoreFoundation)] private static partial nint CFDictionaryCreate(nint allocator, nint* keys, nint* values, nint count, nint keyCallbacks, nint valueCallbacks);
    [LibraryImport(CoreFoundation)] private static partial void CFRelease(nint value);
}
