# keywarden 計畫一：加密檔與桌面視窗

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 做出使用者自己就能用的桌面版：加密保存、搜尋複製、上鎖、系統金鑰中心、匯出匯入。

**Architecture:** `Keywarden.Core` 放資料規則、加密、存檔、匯出匯入與系統金鑰中心，不依賴 UI。`Keywarden.App` 是常駐系統匣的 Avalonia 程式，由 `VaultController` 集中管理解鎖狀態。核准、`kw` 與 MCP 屬於計畫二，本計畫不預留空殼。

**Tech Stack:** .NET 10、Avalonia 12.2.2、Avalonia.Controls.DataGrid 12.1.2、NSec.Cryptography 26.4.0、CsvHelper 34.1.0、xunit.v3 3.2.2、Avalonia.Headless.XUnit 12.2.2

**Spec:** `docs/superpowers/specs/2026-12-29-keywarden-design.md`（本計畫涵蓋第 5、6、8、9 節，與第 10 節第 1、2、8 項及第 9 項的對應部分）

## Global Constraints

- `net10.0`、`Nullable` 開啟、`TreatWarningsAsErrors` 開啟；支援 win-x64 與 osx-arm64。
- 介面與錯誤訊息用繁體中文；測試名稱用中文，照 ai-usage-bar 的寫法。
- 密碼、主密碼、金鑰不得出現在 log、例外訊息、`ToString()` 或未加密的暫存檔。
- 解密失敗、檔案不存在、欄位缺漏一律拋錯，不得回傳空白資料庫。
- 主密碼至少 12 字元；Argon2id 記憶體 65536 KiB、3 次、平行度 1；資料用 AES-256-GCM，nonce 12 bytes、tag 16 bytes。
- 自動測試只用假資料與暫存目錄；系統金鑰中心的測試使用 `keywarden-test-<guid>` 名稱，結束時刪除。
- 在分支 `feat/vault-desktop` 工作；每個 commit 照 `workspace:commit` 執行。

## Review Focus

1. macOS 輸入的中文或重音字可能是 NFD：與 NFC 的相同名稱應視為重複（Task 2）。
2. 存檔失敗（唯讀、磁碟滿、檔案被鎖）：顯示錯誤、原檔不變、編輯中的內容仍在（Task 3、7）。
3. Excel 另存的 Big5 CSV：拒絕並說明要存成 UTF-8，不匯入亂碼（Task 4）。
4. 30 秒內連續複製兩筆：第一筆的計時不得清掉第二筆（Task 8）。
5. 編輯視窗開著時自動上鎖：視窗關閉、內容清除、不得寫入；在視窗中打字算有操作，會重新計時（Task 6、7）。

## 檔案配置

```
Keywarden.slnx  Directory.Build.props  global.json  .gitignore  .gitattributes
src/Keywarden.Core/
  Vault/VaultData.cs        資料模型與增刪改規則
  Vault/SealedFile.cs       加密檔格式
  Vault/VaultStore.cs       存檔、備份、還原、VaultSession
  Transfer/EncryptedExport.cs  Transfer/CsvTransfer.cs  Transfer/ImportPlan.cs
  Keys/IKeyStore.cs  Keys/WindowsKeyStore.cs  Keys/MacKeyStore.cs
  AppPaths.cs  Settings.cs
src/Keywarden.App/
  Program.cs  App.axaml(.cs)  SingleInstance.cs  StartupRegistration.cs
  VaultController.cs  AutoLock.cs  ScreenLockWatcher.cs  ClipboardGuard.cs
  Views/ UnlockView MainWindow EntryEditor SettingsView ExportDialog ImportDialog
  macOS/Info.plist
tests/Keywarden.Tests/
scripts/publish-windows.ps1  scripts/create-macos-app.sh
```

`global.json`、`.gitignore`、`.gitattributes`、`SingleInstance.cs`、`StartupRegistration.cs`、`TempDir.cs` 與 macOS 打包腳本，從 `C:\Work\projects\personal\products\ai-usage-bar` 複製後改名；該專案只讀不改。

---

### Task 1：專案骨架與加密檔格式

**Files:** Create 根目錄設定檔、三個 csproj、`src/Keywarden.Core/Vault/SealedFile.cs`；Test `tests/Keywarden.Tests/SealedFileTests.cs`

**Interfaces（Produces）:**

```csharp
public sealed record KdfParams(int MemoryKiB, int Passes)
{ public static readonly KdfParams Default = new(65536, 3); }
public sealed record KeySlot(KdfParams Kdf, byte[] Salt, byte[] Nonce, byte[] WrappedKey)
{ public static KeySlot Create(string password, ReadOnlySpan<byte> dataKey, KdfParams kdf); }
public sealed record OpenedFile(byte[] Plain, byte[] DataKey, KeySlot Slot);
public enum FileKind { Vault, Export }
public sealed class SealedFileException(string message) : Exception(message);
public static class SealedFile
{
    public static byte[] Seal(FileKind kind, ReadOnlySpan<byte> plain, ReadOnlySpan<byte> dataKey, KeySlot slot);
    public static OpenedFile OpenWithPassword(FileKind kind, byte[] file, string password);
    public static OpenedFile OpenWithKey(FileKind kind, byte[] file, ReadOnlySpan<byte> dataKey);
}
```

檔案格式依序為：4 bytes 識別碼（`KWV1` 或 `KWX1`）、int32 little-endian 檔頭長度、UTF-8 JSON 檔頭（KDF 參數、salt、包裝 nonce、包裝後金鑰、內容 nonce）、密文加 tag。密文之前的所有 bytes 都是內容加密的 associated data。主密碼先做 NFC 正規化再轉 UTF-8。

- [ ] **Step 1：建立骨架**。`Directory.Build.props` 的版本為 0.1.0。執行 `dotnet build Keywarden.slnx`，預期 0 警告、0 錯誤。
- [ ] **Step 2：寫失敗的測試**

```csharp
static readonly KdfParams Fast = new(8192, 1);
[Fact] void 用密碼與金鑰都能開啟();                 // 兩種開法的 Plain 都等於原文
[Fact] void 預設參數可以開啟();                     // KdfParams.Default 往返一次
[Fact] void 每次封存的內容都不同();                 // 同輸入兩次 Seal，bytes 不相等
[Fact] void 檔案中找不到明文();                     // 原文含 "db.example"、"資料庫"，IndexOf 為 -1
[Fact] void 改動任一位元組都無法開啟();             // OpenWithKey 逐 byte 翻轉，全部拋 SealedFileException
[Fact] void 改動檔頭後用密碼也無法開啟();           // 檔頭區每隔 7 bytes 抽測 OpenWithPassword
[Theory, InlineData(0), InlineData(3), InlineData(20)] void 截斷的檔案會拋錯(int length);
[Fact] void 匯出檔不能當成保管檔開啟();
[Fact] void 檔頭要求過多記憶體時拒絕();             // MemoryKiB > 1048576 或 Passes > 10，推導前就拋錯
[Fact] void 密碼錯誤的訊息同時提到檔案損壞();       // 訊息為「密碼錯誤，或檔案已損壞」
```

- [ ] **Step 3：確認失敗**。`dotnet test --project tests/Keywarden.Tests --filter-class Keywarden.Tests.SealedFileTests`
- [ ] **Step 4：實作**。KDF 用 NSec 的 `Argon2id`（`DegreeOfParallelism = 1`，salt 16 bytes），加密用內建 `AesGcm`。所有格式錯誤都轉成 `SealedFileException`。
- [ ] **Step 5：確認通過並提交**。`feat(core): 加密檔格式`

### Task 2：資料模型與規則

**Files:** Create `src/Keywarden.Core/Vault/VaultData.cs`；Test `VaultDataTests.cs`

**Interfaces（Produces）:**

```csharp
public sealed record CredentialEntry(string Id, string Name, string Environment, string Host,
    string Account, string Password, string Description, DateTimeOffset UpdatedAt);
public sealed record EnvironmentDef(string Name, string Color, bool AlwaysAsk);
public sealed record VaultData(ImmutableArray<CredentialEntry> Entries, ImmutableArray<EnvironmentDef> Environments)
{
    public static VaultData CreateDefault();
    public VaultData Upsert(CredentialEntry entry);            // Id 為空字串表示新增
    public VaultData Remove(string id);
    public VaultData UpsertEnvironment(string? oldName, EnvironmentDef env);
    public VaultData RemoveEnvironment(string name);
    public IEnumerable<CredentialEntry> Search(string text, string? environment);
    public byte[] ToJson();
    public static VaultData FromJson(ReadOnlySpan<byte> json);
}
public sealed class VaultRuleException(string message) : Exception(message);
public static class EntryKey { public static string Of(CredentialEntry e); }
```

`Id` 是 6 字元、小寫英數且不含易混淆字元，由 `RandomNumberGenerator` 產生，碰撞時重產。

- [ ] **Step 1：寫失敗的測試**

```csharp
[Fact] void 預設環境();       // PRD(AlwaysAsk=true, "#D13438")、Staging(false)、Dev(false)
[Fact] void 名稱環境主機帳號相同時拒絕新增();       // " DB " 與 "db" 視為相同
[Fact] void 組合字元與預組字元視為相同();           // "e\u0301" 與 "\u00e9"
[Fact] void 更新自己不算重複();
[Theory, InlineData("名稱"), InlineData("環境")] void 必填欄位空白時拒絕(string field);
[Fact] void 環境不在清單時拒絕();
[Fact] void 環境改名會同步帳密();
[Fact] void 使用中的環境不能刪除();
[Fact] void 密碼前後空白原樣保留();                 // " p@ss " 往返後不變
[Fact] void 搜尋比對名稱主機帳號說明但不比對密碼();
[Fact] void ToString不含密碼();
[Fact] void 缺少必要欄位的Json會拋錯();             // 不得補成空清單
```

- [ ] **Step 2：確認失敗，實作，確認通過**。`EntryKey` 為四欄 `Trim()`、NFC、`ToUpperInvariant()` 後以 `\u001f` 相接。JSON 用 source-generated `System.Text.Json`，並開啟必要欄位檢查。
- [ ] **Step 3：提交**。`feat(core): 帳密資料與環境規則`

### Task 3：存檔、備份與變更主密碼

**Files:** Create `src/Keywarden.Core/Vault/VaultStore.cs`、`AppPaths.cs`；Test `VaultStoreTests.cs`

**Interfaces:** Consumes Task 1、2。Produces：

```csharp
public sealed class VaultStore(string directory, KdfParams kdf, TimeProvider time)
{
    public bool Exists { get; }                                // vault.kwv 是否存在
    public VaultSession Create(string password);               // 已存在時拋 InvalidOperationException
    public VaultSession Unlock(string password);
    public VaultSession UnlockWithKey(ReadOnlySpan<byte> dataKey);
    public IReadOnlyList<BackupInfo> ListBackups();            // 新到舊
    public void RestoreBackup(BackupInfo backup);              // 現有檔改名為 vault.damaged-<時間>.kwv
}
public sealed record BackupInfo(string Path, DateTimeOffset CreatedAt);
public sealed class VaultSession : IDisposable                 // Dispose 時清除金鑰
{
    public VaultData Data { get; }
    public void Save(VaultData data);                          // 成功後才更新 Data
    public bool VerifyPassword(string password);
    public void ChangePassword(string newPassword);
    public byte[] CopyDataKey();
}
public sealed record AppPaths(string Directory) { public static AppPaths Default { get; } }
```

`AppPaths.Default` 是 `LocalApplicationData/keywarden`；設了環境變數 `KEYWARDEN_HOME` 就用它。
`AppPaths` 另有 `string KeyService { get; }`：預設目錄為 `keywarden`，其他目錄為 `keywarden-` 加路徑雜湊前 12 碼，避免測試覆寫真實金鑰。

- [ ] **Step 1：寫失敗的測試**

```csharp
[Fact] void 建立後可用密碼與金鑰解鎖();
[Fact] void 主密碼少於12字元時拒絕();
[Fact] void 已有檔案時不能再建立();
[Fact] void 只保留最近5份備份();                    // 存 8 次後 ListBackups().Count == 5
[Fact] void 存檔失敗時原檔與Data都不變();           // 以 FileShare.None 鎖住暫存檔路徑
[Fact] void 殘留的暫存檔不影響開啟();               // 模擬寫到一半中斷
[Fact] void 變更密碼後舊密碼與舊金鑰都失效且舊備份已刪除();
[Fact] void 損壞時可從備份還原且保留損壞檔();
[Fact] void 目錄中沒有任何檔案含明文();             // 掃描整個目錄
[Fact] void 自訂目錄的KeyService與預設不同();
[Fact] void Dispose後Save與CopyDataKey拋ObjectDisposedException();
```

- [ ] **Step 2：確認失敗，實作，確認通過**。`Save` 的順序是：寫 `vault.kwv.tmp`、`Flush(true)`、複製現有檔到 `backups/`、`File.Move(overwrite: true)`、清理多餘備份。`ChangePassword` 產生新的資料金鑰，成功置換後才刪除全部備份。
- [ ] **Step 3：提交**。`feat(core): 保管檔存取與備份`

### Task 4：匯出與匯入

**Files:** Create `src/Keywarden.Core/Transfer/*.cs`；Test `TransferTests.cs`、`Fixtures/export-win.kwx`

**Interfaces:** Consumes Task 1、2。Produces：

```csharp
public sealed record ImportSource(ImmutableArray<ImportRow> Rows, ImmutableArray<EnvironmentDef> Environments);
public sealed record ImportRow(int Line, CredentialEntry Entry);
public static class EncryptedExport
{
    public static byte[] Write(VaultData data, string password, KdfParams kdf);
    public static ImportSource Read(byte[] file, string password);
}
public static class CsvTransfer { public static byte[] Write(VaultData data); public static ImportSource Read(byte[] file); }
public enum ConflictChoice { Skip, Overwrite }
public sealed record ImportConflict(ImportRow Incoming, CredentialEntry Existing);
public sealed record ImportPlan(ImmutableArray<ImportRow> New, ImmutableArray<ImportConflict> Conflicts,
    ImmutableArray<string> Errors, ImmutableArray<EnvironmentDef> NewEnvironments)
{
    public static ImportPlan Build(VaultData current, ImportSource source);
    public VaultData Apply(VaultData current, IReadOnlyDictionary<int, ConflictChoice> choicesByLine);
}
```

- [ ] **Step 1：寫失敗的測試**

```csharp
[Fact] void 加密匯出往返六個欄位一致();
[Fact] void 可開啟Windows產生的固定檔();            // Fixtures/export-win.kwx，假資料；macOS 也跑這個測試
[Fact] void CSV往返一致();                          // 逗號、引號、換行、中文、開頭為 "=" 的密碼、前後空白
[Fact] void CSV標題與編碼();                        // BOM 開頭，標題「名稱,環境,主機,帳號,密碼,說明」
[Fact] void 非UTF8的CSV拒絕();                      // 訊息含「請另存為 UTF-8」
[Fact] void CSV缺少必要標題時拒絕();                // 訊息列出缺少的標題
[Fact] void 檔案內自己重複的列視為錯誤();           // 訊息含兩個行號
[Fact] void 預覽分出新增重複與錯誤();
[Fact] void 沒見過的環境一律每次都要核准();         // 來源標為 false 也改成 true
[Fact] void 已存在的環境保留本機設定();
[Fact] void 略過與覆蓋依選擇套用();                 // 覆蓋保留既有 Id
[Fact] void 有衝突沒選擇時拋錯();
```

- [ ] **Step 2：確認失敗，實作，確認通過**。UTF-8 用 `new UTF8Encoding(false, throwOnInvalidBytes: true)` 解碼。有錯誤的列不匯入，其他列仍可匯入。
- [ ] **Step 3：提交**。`feat(core): 加密與 CSV 匯出匯入`

### Task 5：系統金鑰中心

**Files:** Create `src/Keywarden.Core/Keys/*.cs`；Test `KeyStoreTests.cs`

**Interfaces（Produces）:**

```csharp
public interface IKeyStore { void Save(ReadOnlySpan<byte> key); byte[]? Load(); void Delete(); }  // 找不到回 null，其他錯誤拋 KeyStoreException
public static class KeyStores { public static IKeyStore ForCurrentPlatform(string service); }
public sealed class KeyStoreException(string message, int code) : Exception(message);
```

- [ ] **Step 1：寫失敗的測試**：`存取刪除往返`、`覆寫既有金鑰`、`不存在時回傳Null`、`重複刪除不拋錯`，直接使用本機真實金鑰中心與測試專用名稱。
- [ ] **Step 2：確認失敗，實作，確認通過**
  - Windows：P/Invoke `CredWriteW`、`CredReadW`、`CredDeleteW`、`CredFree`，類型 `CRED_TYPE_GENERIC`，保存範圍 `CRED_PERSIST_LOCAL_MACHINE`。
  - macOS：P/Invoke Security.framework 的 `SecItemAdd`、`SecItemUpdate`、`SecItemCopyMatching`、`SecItemDelete`，類別為 generic password，不設同步到 iCloud。不得呼叫 `/usr/bin/security`，因為金鑰會出現在參數中。
- [ ] **Step 3：提交**。`feat(core): 整合系統金鑰中心`。App 一律傳入 `AppPaths.KeyService`。macOS 部分在 Task 10 實機確認前，回報為「未驗證」。

### Task 6：常駐程式、解鎖與自動上鎖

**Files:** Create `src/Keywarden.Core/Settings.cs`、`src/Keywarden.App/` 的程式進入點、`VaultController.cs`、`AutoLock.cs`、`ScreenLockWatcher.cs`、`Views/UnlockView.axaml(.cs)`；Test `VaultControllerTests.cs`、`UnlockViewTests.cs`

**Interfaces:** Consumes Task 3、5。Produces：

```csharp
public sealed record Settings(bool RememberComputer = false, int AutoLockMinutes = 15, bool StartWithSystem = false);
public enum VaultState { Missing, Locked, Unlocked }
public sealed class VaultController(VaultStore store, IKeyStore keys, SettingsStore settings, TimeProvider time)
{
    public VaultState State { get; }
    public VaultData? Data { get; }                            // 上鎖時為 null
    public event Action? StateChanged;
    public Task CreateAsync(string password);
    public Task UnlockAsync(string password);
    public Task<bool> TryUnlockRememberedAsync();              // 無金鑰或金鑰不符時回 false
    public Task SetRememberAsync(bool remember);
    public Task ChangePasswordAsync(string current, string next);
    public Task<bool> VerifyPasswordAsync(string password);
    public void Save(VaultData data);
    public void Lock();
    public void Touch();                                       // 任何鍵盤滑鼠操作
}
```

- [ ] **Step 1：寫失敗的測試**（`FakeTimeProvider` 與記憶體版 `IKeyStore`）

```csharp
[Fact] void 閒置15分鐘上鎖且Data為Null();           // 14:59 未鎖，15:00 上鎖
[Fact] void Touch會重新計時();
[Fact] void 記住的金鑰不符時改用主密碼且刪除舊金鑰();
[Fact] void 金鑰中心出錯時仍可用主密碼();
[Fact] void 變更主密碼後更新金鑰中心();
[Fact] void 變更主密碼後金鑰中心更新失敗會關閉記住並提示();
[Fact] void 關閉記住會刪除金鑰();
[AvaloniaFact] void 建立時兩次密碼不同不能送出();
[AvaloniaFact] void 建立畫面說明忘記密碼無法救回();
[AvaloniaFact] void 建立完成後提醒另存加密備份();
[AvaloniaFact] void 保管檔不見但有備份時先提供還原();   // 建立新檔要另外確認
[AvaloniaFact] void 開啟失敗時提供從備份還原();     // 不出現「建立新檔」
[AvaloniaFact] void 解鎖期間按鈕停用且視窗不凍結();
```

- [ ] **Step 2：確認失敗，實作，確認通過**
  - Argon2id 在背景執行緒執行。上鎖時清除金鑰並清空所有 ViewModel。
  - Windows 用 `Microsoft.Win32.SystemEvents` 的 `SessionSwitch` 與 `PowerModeChanged`。macOS 每 5 秒讀一次 `CGSessionCopyCurrentDictionary` 的 `CGSSessionScreenIsLocked`；兩次檢查的實際間隔超過 30 秒，視為曾經睡眠。
  - 已記住電腦時，解鎖畫面顯示「解鎖」按鈕，不自動解鎖。
  - 系統匣選單為「開啟」「上鎖」「結束」；關閉視窗只隱藏。再次啟動程式時叫出既有視窗。
- [ ] **Step 3：提交**。`feat(app): 解鎖、自動上鎖與系統匣`

### Task 7：帳密清單與編輯

**Files:** Create `src/Keywarden.App/Views/MainWindow.axaml(.cs)`、`EntryEditor.axaml(.cs)`、對應 ViewModel；Test `MainWindowTests.cs`

**Interfaces:** Consumes `VaultController.Data/Save`、`VaultData.Search/Upsert/Remove`。Produces `MainWindow(VaultController, ClipboardGuard)`；分頁先放「帳密」與「設定」，「使用紀錄」「授權」由計畫二加入。

- [ ] **Step 1：寫失敗的測試**

```csharp
[AvaloniaFact] void 搜尋與環境篩選同時生效();
[AvaloniaFact] void 清單密碼顯示為固定長度圓點();   // 不洩漏長度
[AvaloniaFact] void 按住才顯示密碼放開就遮住();
[AvaloniaFact] void 編輯器說明欄提示AI看得到();     // 「AI 看得到這一欄，不要寫密碼」
[AvaloniaFact] void 重複時在編輯器顯示錯誤且不關閉();
[AvaloniaFact] void 存檔失敗時保留輸入內容();
[AvaloniaFact] void 刪除前要確認();
[AvaloniaFact] void 編輯中上鎖會關閉視窗且不寫入();
[AvaloniaFact] void 沒有資料時顯示新增與匯入入口();
```

- [ ] **Step 2：確認失敗，實作，確認通過**。版面照設計第 8 節，環境名稱旁以圓點顯示顏色，不只靠顏色辨識。
- [ ] **Step 3：截圖**。用 Headless 輸出清單、編輯器、解鎖三張圖到 `artifacts/screenshots/`，自己先看過版面。
- [ ] **Step 4：提交**。`feat(app): 帳密清單與編輯`

### Task 8：剪貼簿保護

**Files:** Create `src/Keywarden.App/ClipboardGuard.cs`；Modify `MainWindow.axaml(.cs)`；Test `ClipboardGuardTests.cs`

**Interfaces（Produces）:**

```csharp
public interface IClipboardAccess { Task SetAsync(string text, bool secret); Task<string?> GetTextAsync(); Task ClearAsync(); }
public sealed class ClipboardGuard(IClipboardAccess clipboard, TimeProvider time)
{
    public Task CopySecretAsync(string text);                  // 30 秒後清除
    public Task CopyPlainAsync(string text);                   // 主機、帳號，不清除
    public Task ClearIfOwnedAsync();                           // 結束程式時呼叫
}
```

- [ ] **Step 1：寫失敗的測試**：`30秒後清空`、`內容已換成別的就不清`、`連續複製時以最後一次重新計時`、`結束程式時清空`、`剪貼簿被占用時重試後顯示錯誤`（最多 3 次，間隔 100 ms）。
- [ ] **Step 2：確認失敗，實作，確認通過**。用 `DataTransferItem.SetText` 加 `DataFormat.CreateBytesPlatformFormat`：
  - Windows 加 `ExcludeClipboardContentFromMonitorProcessing`、`CanIncludeInClipboardHistory`、`CanUploadToCloudClipboard`，值都是 4 bytes 的 0。
  - macOS 加 `org.nspasteboard.ConcealedType`，值為空陣列。
- [ ] **Step 3：Windows 實機確認**。用假密碼複製，按 Win+V，歷史中不得出現。
- [ ] **Step 4：提交**。`feat(app): 剪貼簿自動清除`

### Task 9：設定與匯出匯入畫面

**Files:** Create `Views/SettingsView`、`ExportDialog`、`ImportDialog`；複製並修改 `StartupRegistration.cs`；Test `SettingsViewTests.cs`、`TransferDialogTests.cs`

**Interfaces:** Consumes Task 4 的匯出匯入 API、Task 6 的 `VaultController`。

- [ ] **Step 1：寫失敗的測試**

```csharp
[AvaloniaFact] void 開啟記住電腦前先說明風險();     // 含「同一登入帳號下的惡意程式可能取得金鑰」
[AvaloniaFact] void 兩種匯出都要重新輸入主密碼();
[AvaloniaFact] void CSV匯出前警告內容是明文();
[AvaloniaFact] void 匯出檔密碼至少12字元且輸入兩次();
[AvaloniaFact] void 匯入預覽顯示三種筆數();
[AvaloniaFact] void 重複項目可套用到其餘全部();
[AvaloniaFact] void 取消匯入不變更任何資料();
[AvaloniaFact] void CSV匯入完成後提醒刪除原檔();
[AvaloniaFact] void 使用中的環境刪除時顯示原因();
```

- [ ] **Step 2：確認失敗，實作，確認通過**。設定頁包含：記住這台電腦、自動上鎖分鐘數（1 到 240）、開機啟動、環境清單、變更主密碼、從備份還原。匯出檔先寫同目錄暫存檔再改名；失敗時刪除暫存檔。
- [ ] **Step 3：提交**。`feat(app): 設定與匯出匯入`

### Task 10：打包、說明與實機驗收

**Files:** Create `scripts/publish-windows.ps1`、`scripts/create-macos-app.sh`、`src/Keywarden.App/macOS/Info.plist`、`README.md`、`AGENTS.md`、`CLAUDE.md`（內容為 `@AGENTS.md`）、`docs/manual.md`

- [ ] **Step 1：打包腳本**。Windows 輸出 self-contained 資料夾 `artifacts/win-x64/`；macOS 輸出 ad-hoc 簽章的 `artifacts/Keywarden.app`。`.ps1` 存成 UTF-8 with BOM。
- [ ] **Step 2：文件**。手冊寫明忘記主密碼無法救回、記住電腦的風險、CSV 是明文，以及 keywarden 不取代 `dev-secrets`。`AGENTS.md` 寫明 agent 不得讀使用者的保管檔與真實金鑰中心項目。
- [ ] **Step 3：完整測試**。`dotnet test`，預期全部通過；`dotnet list package --vulnerable --include-transitive`，預期沒有已知弱點。
- [ ] **Step 4：Windows 實機**。設 `KEYWARDEN_HOME` 為暫存目錄，用假資料走完：建立、新增三筆、記住電腦、重開、複製與清空、Win+L 後確認上鎖、匯出、匯入。結束後刪除金鑰中心的測試項目。
- [ ] **Step 5：macOS 實機**。需要使用者的 Mac：跑完整測試與 Step 4 的流程，再重新打包一次，確認鑰匙圈是否重新詢問。沒跑之前，所有 macOS 項目回報為「未驗證」。
- [ ] **Step 6：提交**。`docs: 新增使用手冊與打包腳本`
