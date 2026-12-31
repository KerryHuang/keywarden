# Windows Hello／Touch ID 解鎖 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 平常用 Windows Hello 或 Touch ID 解鎖，上鎖時不留任何免驗證的金鑰；另外在下載新版時顯示進度。

**Architecture:** `IUserKey` 是兩個平台的硬體金鑰，只負責「通過驗證後給出同一個 32 bytes 秘密」。`HelloUnlock` 用這個秘密包住資料金鑰，存成 `hello.json`。`VaultController` 管理驗證流程與解鎖狀態，Broker 與畫面都只透過它。

**Tech Stack:** .NET 10、Avalonia 12、WinRT ABI（函式指標，不加套件）、CryptoKit（Swift dylib）、xunit.v3。

**Spec:** `docs/superpowers/specs/2026-12-31-hello-unlock-design.md`

## Global Constraints

- 上鎖時沒有任何路徑能不經驗證取得資料；新版不寫入 `IKeyStore`，只讀取與刪除。
- 等待期限 2 分鐘；上鎖的結束碼 121；協定不變。
- `hello.json` 不進備份；硬體金鑰名稱沿用 `AppPaths.KeyService`。
- 秘密、簽章、金鑰用完以 `CryptographicOperations.ZeroMemory` 清除，不進 log 與例外訊息。
- 系統呼叫不佔住 UI 執行緒；`VaultController` 的成員都在 UI 執行緒呼叫。
- 目標框架維持 `net10.0`，同一份專案在 Mac 可建置與測試。
- 介面文字用 `T()`／`{l:T}`，英文加在 `English.resx`。Mac 顯示 Touch ID，Windows 顯示 Windows Hello。
- 測試與手動執行不碰真實保管檔與 `keywarden` 金鑰。

## Review Focus

1. 驗證視窗還開著時電腦鎖定，回來才通過：維持上鎖（任務 2）。
2. AI 的要求逾時後使用者才通過：不解鎖；但使用者中途自己按過按鈕就要解鎖（任務 2）。
3. 設定途中取消或程式中斷：主密碼與舊金鑰至少一個仍可用（任務 2）。
4. `hello.json` 被改壞、截斷或來自另一個平台：說明失效並改用主密碼，不當掉（任務 1）。
5. 連續按解鎖，同時有多個要求：只有一個系統視窗（任務 2、3）。

---

### Task 1: 包住資料金鑰的 `HelloUnlock`

**Files:**
- Create: `src/Keywarden.Core/Keys/IUserKey.cs`、`src/Keywarden.Core/Keys/HelloUnlock.cs`
- Modify: `src/Keywarden.Core/AppPaths.cs`（加 `Hello` = `hello.json`）、`src/Keywarden.Core/Vault/SealedFile.cs`（`Decrypt` 改 internal）
- Test: `tests/Keywarden.Tests/HelloUnlockTests.cs`、`tests/Keywarden.Tests/VaultFixture.cs`（加 `FakeUserKey`）

**Interfaces:**
- Produces:
  - `enum UserKeyStatus { Available, None, Unavailable }`（None：確定沒有；Unavailable：暫時不能用或無法判斷）
  - `enum UserKeyError { Canceled, Lost, Unavailable }`；`sealed class UserKeyException(UserKeyError error) : Exception`
  - `sealed record UserKeySecret(byte[] State, byte[] Secret)`，`ToString()` 不含內容
  - `interface IUserKey { string Platform { get; } UserKeyStatus Status(); UserKeySecret Create(string reason, CancellationToken cancel); byte[] Derive(byte[] state, string reason, CancellationToken cancel); void Delete(); }`。同步、會等使用者；呼叫端放背景執行緒
  - `sealed class HelloUnlock(IUserKey key, string path)`：`bool Enabled`（檔案存在）、`UserKeyStatus Status()`、`void Enable(ReadOnlySpan<byte> dataKey, string reason, CancellationToken)`、`void Rewrap(ReadOnlySpan<byte> dataKey, string reason, CancellationToken)`、`byte[] Load(string reason, CancellationToken)`、`void Disable()`

- [ ] **Step 1: 寫測試** `HelloUnlockTests`
  - `開啟後可取回同一把金鑰`；`檔案不含資料金鑰與秘密`（原文、hex、base64 都找不到）
  - `取消開啟時不留下檔案`；`開啟時舊檔先失效`
  - `檔案損壞或來自別的平台時回報失效`：Theory，內容為空、截斷 JSON、`Platform` 改掉、`State` 改一個 byte、密文改一個 byte、`Version` 為 99，都得到 `UserKeyError.Lost`，而不是其他例外
  - `硬體金鑰換掉後回報失效`；`取消與暫時不能用照原樣回報且檔案保留`
  - `重新包住後取回新的金鑰`；`關閉會刪除檔案與硬體金鑰`；`重複關閉不拋錯`
- [ ] **Step 2:** `dotnet build tests/Keywarden.Tests`，預期因型別不存在而失敗
- [ ] **Step 3: 實作。** 檔案為 `{Version:1, Platform, State, Nonce, Wrapped}` JSON，用 `AtomicFile.Write` 寫入。AES-256-GCM，AAD 為 `"keywarden-hello-1\0" + Platform + "\0" + State`。`Enable` 先 `Disable`，再 `Create`、寫檔、讀回並解開比對，任何失敗都 `Disable` 後拋出。
- [ ] **Step 4:** `HelloUnlockTests` 全部通過
- [ ] **Step 5: Commit** `feat(core): 以硬體金鑰包住資料金鑰`

### Task 2: `VaultController` 的驗證、升級與後續處理

**Files:**
- Modify: `src/Keywarden.App/VaultController.cs`、`src/Keywarden.Core/Keys/IKeyStore.cs`（移除 `Save`）、`WindowsKeyStore.cs`、`MacKeyStore.cs`
- Test: `tests/Keywarden.Tests/VaultControllerTests.cs`、`KeyStoreTests.cs`、`VaultFixture.cs`

`IKeyStore.Save` 從產品程式移除，讓「不再寫入」由編譯器保證；平台測試改用測試專案內的寫入輔助建立舊項目。

**Interfaces:**
- Consumes: Task 1
- Produces（`VaultController`，建構子在 `IKeyStore keys` 後加 `HelloUnlock hello`）:
  - `bool HelloEnabled`
  - `enum UnlockMethod { Password, Hello, Upgrade, Legacy }`；`Task<UnlockMethod> GetUnlockMethodAsync()`
  - `enum HelloResult { Unlocked, Canceled, Lost, Unavailable, Superseded }`
  - `Task<HelloResult> UnlockWithHelloAsync(bool byUser, CancellationToken cancel = default)`：共用進行中的驗證；`Upgrade` 時走升級
  - `Task<bool> UnlockLegacyAsync()`：只在 `Legacy` 時可用
  - `bool AutoPrompt`：取消後為 false；`ResetAutoPrompt()` 與上鎖時恢復 true
  - `Task<HelloResult> EnableHelloAsync()`、`Task DisableHelloAsync()`
  - `enum HelloFollowUp { None, Offer, Renew }`；`HelloFollowUp TakeFollowUp()`：主密碼解鎖後讀一次就清掉
  - `ReadAsync()`、`AuditAsync()`：沒有解鎖就回 null／保留，不讀任何金鑰
- 移除：`TryUnlockRememberedAsync`、`SetRememberAsync`、`RefreshKeyAsync`、`StoreKeyAsync`

- [ ] **Step 1: 寫測試**（取代原本「記住」的測試）
  - 一般：`開啟後可用Hello解鎖`、`取消後維持上鎖且不再自動跳`、`再次上鎖後恢復自動跳`、`暫時不能用時保留設定`
  - 作廢：`驗證途中上鎖即使通過也不解鎖`、`要求全部離開後才通過不解鎖`、`使用者接手後要求離開仍會解鎖`、`同時多次要求只驗證一次`、`驗證途中還原備份時不解鎖`
  - 失效：`硬體金鑰不見後以主密碼解鎖會要求重新設定`、`還原備份使金鑰不符時同樣處理`
  - 主密碼：`變更主密碼後重新包住並可用Hello解鎖`、`變更時取消驗證會關閉Hello並說明且新密碼有效`
  - 升級：`可用Hello時以舊金鑰完成升級並刪除舊金鑰`、`升級取消後舊金鑰仍在`、`沒有Hello時舊金鑰仍可按一下解鎖`、`暫時不能用時只能輸入主密碼`、`主密碼解鎖後刪除舊金鑰並提議設定`、`變更主密碼後刪除舊金鑰`、`舊金鑰失效時改用主密碼`
  - 不洩漏：`上鎖時讀取不會取用舊金鑰也不會驗證`（`Keys.Loads == 0`、`UserKey.Prompts == 0`）
  - `硬體金鑰不在畫面執行緒存取`
- [ ] **Step 2:** 建置失敗，確認測試先行
- [ ] **Step 3: 實作。** 一次驗證是一個物件，記錄工作、取消來源、是否由使用者發起、等待中的要求數；要求數歸零且不是使用者發起時取消並標記作廢。解鎖沿用 `OpenAsync(open, requests)` 的上鎖次數檢查。升級順序：讀舊金鑰 → 開啟保管檔確認金鑰有效 → `hello.Enable` → 刪舊金鑰 → `RememberComputer = false` → 設為已解鎖。
- [ ] **Step 4:** `VaultControllerTests`、`KeyStoreTests` 通過
- [ ] **Step 5: Commit** `feat(app): 解鎖改由硬體金鑰驗證並可從 0.4.0 升級`

### Task 3: 程式與 AI 的要求

**Files:**
- Modify: `src/Keywarden.App/Broker/BrokerService.cs`、`Broker/UiApprover.cs`、`ScreenLockWatcher.cs`、`App.axaml.cs`
- Test: `tests/Keywarden.Tests/BrokerTests.cs`、`UnlockViewTests.cs`、`ScreenLockWatcherTests.cs`

**Interfaces:**
- Consumes: `UnlockWithHelloAsync`、`AutoPrompt`、`HelloEnabled`
- Produces:
  - `static bool ScreenLockWatcher.IsLocked()`：即時查詢（Windows 用 `WTSQuerySessionInformation` 的 `WTSSessionInfoEx`，Mac 用現有的 `MacIsLocked`）；查不到時視為沒鎖
  - `UiApprover(VaultController vault, Action<string> showMain, TimeProvider time, Func<bool> screenLocked)`
  - `IApprover.RequestUnlockAsync(string? source, CancellationToken cancel)`；`source` 為 null 表示列清單，說明文字為「有程式要求列出帳密名稱。」

- [ ] **Step 1: 寫測試**
  - `上鎖時事先授權的要求要先驗證`：驗證前沒有執行；解鎖後不再詢問核准就執行
  - `上鎖時列清單會要求解鎖`（已開 Hello）、`沒開Hello時列清單立即回報上鎖`
  - `兩分鐘沒有驗證就拒絕且結束碼為上鎖`、`逾時後才通過不解鎖`
  - `取消後新要求只顯示畫面不跳驗證`、`螢幕鎖定時立即拒絕且不跳驗證`、`多個要求共用一次驗證`
  - `還留著舊金鑰時上鎖的要求不能取用`
  - `執行途中上鎖時結束碼下次解鎖補寫`（既有測試維持通過）
- [ ] **Step 2:** 執行，確認新測試失敗
- [ ] **Step 3: 實作。** `ListAsync` 在 `HelloEnabled` 時走 `ReadOrUnlockAsync(null, cancel)`，否則維持 `ReadAsync`。`UiApprover` 顯示視窗後，`HelloEnabled && AutoPrompt` 才呼叫 `UnlockWithHelloAsync(byUser: false, 含逾時的取消)`。
- [ ] **Step 4:** `BrokerTests`、`UnlockViewTests`、`ScreenLockWatcherTests`、`CliEndToEndTests` 通過
- [ ] **Step 5: Commit** `feat(broker): 上鎖時的要求要先通過本人驗證`

### Task 4: 解鎖畫面與設定頁

**Files:**
- Modify: `Views/UnlockView.axaml(.cs)`、`Views/SettingsView.axaml(.cs)`、`Views/MainWindow.axaml.cs`、`App.axaml.cs`、`src/Keywarden.Core/Text/English.resx`
- Test: `UnlockViewTests.cs`、`SettingsViewTests.cs`、`MainWindowTests.cs`、`Screenshots.cs`

**Interfaces:**
- Produces: `MainWindow.PromptUnlock()`：使用者打開視窗時呼叫，恢復自動跳並開始驗證；`static class HelloText { string Name; }`（Windows Hello／Touch ID）
- `App` 的 `Open()` 分成使用者打開（呼叫 `PromptUnlock`）與要求觸發（不呼叫）

- [ ] **Step 1: 寫測試**
  - 解鎖畫面四種模式的標題、按鈕與可見欄位；`打開主視窗時自動驗證`、`自動上鎖後不自動驗證`、`取消後可再按或改用主密碼`、`失效時顯示原因並切到主密碼`、`沒有Hello的舊設定會提醒確認主密碼`
  - 設定頁：`開啟後顯示已開啟`、`取消後維持關閉`、`沒有Hello時不能開啟並說明`、`關閉會刪除`、`舊設定可在這裡關閉`
  - 主視窗：`主密碼解鎖後提議設定Hello`、`失效後直接重新設定且取消時說明`
- [ ] **Step 2:** 執行，確認失敗
- [ ] **Step 3: 實作**，補英文對照；`LangTests` 通過
- [ ] **Step 4:** 相關測試通過，並看過兩種語言、兩種外觀的截圖
- [ ] **Step 5: Commit** `feat(app): Windows Hello 與 Touch ID 的解鎖畫面與設定`

### Task 5: Windows 硬體金鑰

**Files:**
- Create: `src/Keywarden.Core/Keys/WindowsHelloKey.cs`
- Test: `tests/Keywarden.Tests/UserKeyTests.cs`

**Interfaces:**
- Produces: `sealed class WindowsHelloKey(string name) : IUserKey`；`UserKeys.ForCurrentPlatform(string name)`

- [ ] **Step 1: 寫不需驗證的實機測試**：`狀態查詢不拋錯`、`金鑰不存在時回報失效`、`重複刪除不拋錯`、`已取消時立即回報`；名稱用 `keywarden-test-<guid>`
- [ ] **Step 2:** 執行，確認失敗
- [ ] **Step 3: 實作。** 用 `RoGetActivationFactory` 與函式指標呼叫 `KeyCredentialManager`，介面 ID 與順序取自本機 winmd。輪詢 `IAsyncInfo` 等待，取消時呼叫 `IAsyncInfo.Cancel`。`Create`：32 bytes 亂數為 State，`ReplaceExisting` 建立後簽章，並以公鑰驗證為 PKCS#1 v1.5 SHA-256，不符就拋 `Unavailable`。秘密為 HKDF-SHA256（簽章，info `keywarden-hello-1`）。遠端桌面一律 `Unavailable`；`IsSupportedAsync` 為 false 是 `None`。NotFound → `Lost`；UserCanceled、UserPrefersPassword → `Canceled`；其他 → `Unavailable`。驗證視窗出現時帶到最前面。
- [ ] **Step 4:** 測試通過；以暫存 `KEYWARDEN_HOME` 實機走一次（需要使用者驗證）
- [ ] **Step 5: Commit** `feat(core): 以 Windows Hello 保護金鑰`

### Task 6: macOS 硬體金鑰

**Files:**
- Create: `src/Keywarden.App/macOS/touchid.swift`、`src/Keywarden.Core/Keys/MacTouchKey.cs`
- Modify: `scripts/create-macos-app.sh`
- Test: `tests/Keywarden.Tests/UserKeyTests.cs`

**Interfaces:**
- Produces: `sealed class MacTouchKey : IUserKey`；`libkeywarden-touchid.dylib` 匯出
  - `kw_touch_status() -> Int32`
  - `kw_touch_create(blob, capacity, &blobLength, publicKey65) -> Int32`
  - `kw_touch_agree(blob, blobLength, peer65, reasonUtf8, handle, shared32) -> Int32`
  - `kw_touch_cancel(handle)`

- [ ] **Step 1: 寫測試**：`沒有函式庫時回報沒有而不當掉`（Mac）、`狀態查詢不拋錯`
- [ ] **Step 2:** 在 Mac 執行，確認失敗
- [ ] **Step 3: 實作。** State 為 blob 長度、blob、一次性公鑰。`Create` 建立 Secure Enclave 金鑰（`whenUnlockedThisDeviceOnly`、`privateKeyUsage`＋`userPresence`），產生一次性 P-256 金鑰後丟棄私鑰，再用 `Derive` 取得秘密，等於驗證一次。秘密為 HKDF-SHA256（ECDH 結果，info `keywarden-hello-1`）。`create-macos-app.sh` 在簽章前用 `swiftc -emit-library -O` 編譯到 `Contents/MacOS`。
- [ ] **Step 4:** Mac 上 `dotnet test` 通過、`package-macos.sh` 與 `test-macos-update.sh` 通過；實機走一次，並換新簽章後再解鎖（需要使用者驗證）
- [ ] **Step 5: Commit** `feat(core): 以 Touch ID 與 Secure Enclave 保護金鑰`

### Task 7: 下載進度

**Files:**
- Modify: `src/Keywarden.Core/Update/Updater.cs`、`src/Keywarden.App/UpdateService.cs`、`Views/SettingsView.axaml.cs`、`English.resx`
- Test: `UpdaterTests.cs`、`UpdateServiceTests.cs`、`SettingsViewTests.cs`

**Interfaces:**
- Produces: `sealed record DownloadProgress(long Received, long? Total)`；`Updater.CheckAsync(CancellationToken cancel, Action<DownloadProgress>? progress = null)`；`UpdateService.Progress`（沒在下載時為 null）與 `event Action? ProgressChanged`（在 UI 執行緒）

- [ ] **Step 1: 寫測試**：`有大小時回報到百分之百`、`沒有大小時只回報已下載量`、`下載失敗後清掉進度`、`設定頁顯示百分比`（「正在下載新版… 45%」）、`沒有大小時顯示MB`（「正在下載新版… 12 MB」）、`背景下載時打開設定頁看得到`
- [ ] **Step 2:** 執行，確認失敗
- [ ] **Step 3: 實作。** 每多 1%（沒有大小時每多 1 MB）才通知一次
- [ ] **Step 4:** 測試通過
- [ ] **Step 5: Commit** `feat(update): 下載新版時顯示進度`

### Task 8: 按鈕按下後的回應

使用者在實作途中加入：按「複製」後看不出有沒有成功，類似的地方都要調整。

**Files:**
- Modify: 盤點後決定；至少 `Views/VaultView.axaml(.cs)`
- Test: 對應畫面的測試

- [ ] **Step 1:** 盤點每個按鈕按下後的回應，列出看不出結果的
- [ ] **Step 2: 寫測試**：複製成功後，被按的按鈕本身顯示已複製，約 2 秒後恢復；失敗時不顯示成功；連按或改按另一顆時只有最後一顆顯示
- [ ] **Step 3: 實作**，盤點到的其他位置用同一種做法
- [ ] **Step 4:** 測試通過，看過截圖
- [ ] **Step 5: Commit** `feat(app): 按下按鈕後立即顯示結果`

### Task 9: 文件、版本與整體驗收

**Files:**
- Modify: `README.md`、`docs/manual.md`、`docs/feature.md`、`AGENTS.md`、`Directory.Build.props`（0.5.0）

- [ ] **Step 1:** 改寫手冊的上鎖、事先授權、備份、已知限制；寫明排程在上鎖時不再能無人執行、退回 0.4.0 的影響。`AGENTS.md` 的平台呼叫清單加上兩個新檔
- [ ] **Step 2:** 全域搜尋「記住這台電腦」「認證管理員」「鑰匙圈」，每一處都符合新行為
- [ ] **Step 3:** 全套測試、`package-windows.ps1 -TestBuild`、`test-windows-installer.ps1` 通過
- [ ] **Step 4:** Windows 與 Mac 依設計文件「驗收」實機走一次
- [ ] **Step 5: Commit** `docs: 0.5.0 解鎖方式與版本說明`；跨家族審查整條分支、修正、推送並開 PR
