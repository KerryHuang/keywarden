// 由 create-macos-app.sh 編譯成 libkeywarden-touchid.dylib，給 MacTouchKey.cs 呼叫。
// Secure Enclave 金鑰不需要付費的開發者憑證；鑰匙圈加 Touch ID 才需要。
import CryptoKit
import Foundation
import LocalAuthentication

private let ok: Int32 = 0, canceled: Int32 = 1, lost: Int32 = 2, unavailable: Int32 = 3

private func code(_ error: Error) -> Int32 {
    let e = error as NSError
    if e.domain == LAError.errorDomain {
        switch LAError.Code(rawValue: e.code) {
        case .userCancel, .appCancel, .systemCancel, .userFallback, .authenticationFailed, .invalidContext: return canceled
        default: return unavailable
        }
    }
    if e.domain == NSOSStatusErrorDomain {
        if e.code == Int(errSecUserCanceled) { return canceled }
        if e.code == Int(errSecInteractionNotAllowed) { return unavailable } // 螢幕鎖定中
    }
    return lost // 金鑰不屬於這台電腦，或已不能使用
}

/// 0 可用、1 這台電腦沒有、2 暫時不能用
@_cdecl("kw_touch_status")
public func status() -> Int32 {
    guard SecureEnclave.isAvailable else { return 1 }
    var error: NSError?
    if LAContext().canEvaluatePolicy(.deviceOwnerAuthentication, error: &error) { return 0 }
    return error?.code == LAError.passcodeNotSet.rawValue ? 1 : 2
}

/// 建立金鑰，不需驗證。blob 由系統加密，只有這台電腦能用。
@_cdecl("kw_touch_create")
public func create(_ blob: UnsafeMutablePointer<UInt8>, _ capacity: Int32, _ length: UnsafeMutablePointer<Int32>) -> Int32 {
    guard let access = SecAccessControlCreateWithFlags(nil, kSecAttrAccessibleWhenUnlockedThisDeviceOnly, [.privateKeyUsage, .userPresence], nil) else { return unavailable }
    do {
        let data = try SecureEnclave.P256.KeyAgreement.PrivateKey(accessControl: access).dataRepresentation
        guard data.count <= Int(capacity) else { return unavailable }
        data.copyBytes(to: blob, count: data.count)
        length.pointee = Int32(data.count)
        return ok
    } catch { return unavailable }
}

/// 一次驗證；用完要 kw_touch_free。
@_cdecl("kw_touch_new")
public func new() -> UnsafeMutableRawPointer { Unmanaged.passRetained(LAContext()).toOpaque() }

/// 關閉驗證視窗；還沒開始的也會直接失敗。
@_cdecl("kw_touch_cancel")
public func cancel(_ context: UnsafeMutableRawPointer) { Unmanaged<LAContext>.fromOpaque(context).takeUnretainedValue().invalidate() }

@_cdecl("kw_touch_free")
public func free(_ context: UnsafeMutableRawPointer) { Unmanaged<LAContext>.fromOpaque(context).release() }

/// 驗證後與 peer（未壓縮的 P-256 公鑰，65 bytes）算出共享值，32 bytes。
@_cdecl("kw_touch_agree")
public func agree(_ context: UnsafeMutableRawPointer, _ blob: UnsafePointer<UInt8>, _ length: Int32, _ peer: UnsafePointer<UInt8>, _ reason: UnsafePointer<CChar>, _ shared: UnsafeMutablePointer<UInt8>) -> Int32 {
    let authentication = Unmanaged<LAContext>.fromOpaque(context).takeUnretainedValue()
    authentication.localizedReason = String(cString: reason)
    do {
        let key = try SecureEnclave.P256.KeyAgreement.PrivateKey(dataRepresentation: Data(bytes: blob, count: Int(length)), authenticationContext: authentication)
        let secret = try key.sharedSecretFromKeyAgreement(with: P256.KeyAgreement.PublicKey(x963Representation: Data(bytes: peer, count: 65)))
        secret.withUnsafeBytes { for (i, b) in $0.enumerated() where i < 32 { shared[i] = b } }
        return ok
    } catch { return code(error) }
}
