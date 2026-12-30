# 外觀、中英文、另存備份與自動更新 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 設定頁可選外觀與語言、可自訂另存備份資料夾，並能從 GitHub Releases 下載新版、由使用者按下後安裝。

**Architecture:** 翻譯與環境顯示名稱放 Core，App 與 `kw` 共用；切換語言時主視窗重建內容，保管檔維持解鎖。另存備份是 Core 的檔案邏輯加 App 的背景排程，只讀已加密的保管檔。更新器移植自 `../ai-usage-bar`，安裝由獨立的安裝程式執行。

**Tech Stack:** .NET 10、Avalonia 12.2.2、xunit.v3、Inno Setup 6、GitHub Actions。不新增 NuGet 套件。

**Spec:** `docs/superpowers/specs/2026-12-30-update-theme-language-design.md`（前一份設計 `2026-12-29-keywarden-design.md` 的安全規則仍適用）

## Global Constraints

- 外觀：跟隨系統／淺色／深色；語言：跟隨系統／中文／English。預設都是跟隨系統，立即生效，切換語言不上鎖。
- 環境 `PRD`、`Staging`、`Dev` 只在中文介面顯示為「正式、測試、開發」；保管檔、協定、命令與授權一律用原名。
- 另存備份位置可以不設，預設是空的，沒設定時不提醒。每個位置放 `keywarden-<電腦名稱>` 子資料夾，保留 5 份，只刪自己命名的檔案。
- 更新一定由使用者按下才安裝；有程式正在使用帳密或有未存的編輯時不安裝。只連 GitHub。
- `ServerMessage` 不得加入能攜帶帳號或密碼的欄位；協定只能新增，不能改既有欄位。
- 密碼、主密碼、金鑰不得進 log、例外訊息、設定檔。
- 手動執行一律設 `KEYWARDEN_HOME`，不碰使用者真實的保管檔、金鑰中心項目與 OneDrive。
- **先問使用者**：在本機安裝 Inno Setup、合併 main、建立公開 repo、每次 push 與發布。

## Review Focus

- 使用者自訂了名為「正式」的環境，同時仍有 `PRD`：兩者要分得出來（`PRD` 改顯示原名）。→ Task 1
- 切換語言時正有核准視窗在等：要求不能被取消或自動允許。→ Task 2
- 另存位置是離線的網路磁碟，讀寫會卡住數十秒：存檔、上鎖與結束程式都不能跟著卡。→ Task 4
- 變更主密碼時另存位置離線，幾天後才恢復：舊密碼能開的檔案仍要刪掉。→ Task 3
- 更新安裝到一半失敗，或 `kw mcp` 還在執行：重開後要有一個能用的版本。→ Task 7

---

### Task 1: 翻譯與環境顯示名稱（Core）

**Files:**
- Create: `src/Keywarden.Core/Text/Lang.cs`、`src/Keywarden.Core/Text/English.resx`
- Modify: `src/Keywarden.Core/Settings.cs`、Core 內所有丟給使用者的中文訊息、`Transfer/CsvTransfer.cs`
- Test: `tests/Keywarden.Tests/LangTests.cs`、`TransferTests.cs`、`SettingsViewTests.cs`（設定讀寫）

**Interfaces:**
- Produces:
  - `enum Language { System, Chinese, English }`、`enum Theme { System, Light, Dark }`
  - `Settings` 加 `Theme Theme = Theme.System`、`Language Language = Language.System`（JSON 以字串保存；不認得的值只有該欄位回預設，其他設定保留）
  - `static class Lang { static bool IsEnglish; static void Use(Language choice, CultureInfo system); static string T(string chinese, params object?[] args); }`。未呼叫 `Use` 時是中文。系統文化 `zh*` 為中文，其餘英文。
  - `static class EnvironmentNames { static string Display(string name, IEnumerable<string> all); static string Full(string name, IEnumerable<string> all); }`。`Full` 回傳「開發（Dev）」，沒有對照時等於原名。
- 做法：中文原文就是鍵，`English.resx` 是鍵對英文的對照；內插字串改成 `T("沒有「{0}」這個環境", name)`。`T` 在英文缺鍵時回傳中文原文，由測試擋下缺漏。

- [ ] 測試（先失敗）：
  - `中文原樣英文查表並套用參數`、`系統語言決定預設`（`zh-TW`、`zh-CN` → 中文；`en-US`、`ja-JP` → 英文）
  - `每個T的鍵都有英文且參數編號相同`：掃描 `src/**/*.cs` 與 `*.axaml`，收集 `T("…")` 與 `{l:T …}` 的鍵，與 resx 比對；多出來的 resx 鍵也算失敗
  - `原始碼沒有漏翻的中文`：掃描字串常值，允許清單只含 `Lang.cs`、CSV 中文標題、`EnvironmentNames`
  - `環境名稱只在中文介面換顯示`、`自訂名稱與預設顯示相同時顯示原名`
  - `CSV匯出跟著語言且兩種標題都能匯入`（英文標題 `Name,Environment,Host,Account,Password,Description`；中英混用要報缺欄位）
  - `不認得的外觀與語言回預設但保留其他設定`
  - 改變 `Lang` 的測試放進 `[CollectionDefinition(DisableParallelization = true)]` 的集合，結束時還原中文
- [ ] 確認失敗 → 實作 → 通過；全套測試通過
- [ ] Commit `feat(core): 中英文與環境顯示名稱`

### Task 2: 外觀與語言（App、kw）

**Files:**
- Create: `src/Keywarden.App/T.cs`（XAML 標記延伸）、`src/Keywarden.App/Appearance.cs`
- Modify: 所有 `Views/*.axaml(.cs)`、`App.axaml.cs`（系統匣）、`Broker/*.cs`、`src/Keywarden.Cli/*.cs`、`Screenshots.cs`
- Test: `SettingsViewTests.cs`、`MainWindowTests.cs`、`ApprovalWindowTests.cs`、`CliEndToEndTests.cs`、`CommandLineTests.cs`

**Interfaces:**
- Consumes: Task 1 全部
- Produces:
  - `static class Appearance { static void Apply(Theme theme); }`：設 `Application.Current.RequestedThemeVariant`
  - `VaultController.SettingsChanged` 事件；`MainWindow.Render(bool keepTab)`：語言改變時重建 `VaultView` 並回到設定頁
  - `VaultView(Services, int tab = 0)`
- 決定：
  - 設定頁最上方「外觀」區兩排單選，樣式仿使用者附圖的分段按鈕（`RadioButton` 套樣式，鍵盤方向鍵可切換）
  - 核准視窗不隨語言切換重建，保留原語言直到關閉
  - `kw` 啟動時以 `KEYWARDEN_HOME`／預設位置的 `settings.json` 決定語言；讀不到就跟隨系統
  - `kw` 送出的來源改為固定值 `kw`，顯示時才翻譯；舊紀錄的「kw 命令列」照原樣顯示
  - MCP 工具說明固定英文；`run_with_credential` 的回傳訊息跟著設定
  - 環境：清單、篩選、編輯、紀錄、授權用 `Display`；核准視窗、匯入摘要用 `Full`；設定頁名稱欄顯示原名，旁邊以提示文字顯示中文

- [ ] 測試（先失敗）：`選深色立即套用並保存`、`切換英文後仍解鎖且停在設定頁`、`切換語言時等待中的核准視窗不受影響`、`中文篩選列顯示正式測試開發`、`核准視窗同時顯示中文與原名`、`英文設定時kw的錯誤是英文`、`兩種語言下DB/Dev都能執行`、`舊授權在切換語言後仍有效`、`系統匣文字跟著語言`
- [ ] 確認失敗 → 實作 → 通過
- [ ] `Screenshots` 改為 淺／深 × 中／英，每張人工看過：英文不截斷、按鈕不重疊
- [ ] 全套測試通過；Commit `feat(app): 外觀與中英文切換`

### Task 3: 另存備份的檔案邏輯（Core）

**Files:**
- Create: `src/Keywarden.Core/Vault/BackupCopies.cs`
- Modify: `Vault/VaultStore.cs`、`Vault/SealedFile.cs`、`Settings.cs`
- Test: `tests/Keywarden.Tests/BackupCopiesTests.cs`、`VaultStoreTests.cs`

**Interfaces:**
- Produces:
  - `Settings` 加 `string[]? BackupFolders = null`（讀入時 null 轉空陣列）、`DateTimeOffset? PasswordChangedAt = null`
  - `sealed class BackupCopies(string machine, TimeProvider time) { void Write(string folder, byte[] vault, DateTimeOffset? passwordChangedAt); }`
  - `byte[] VaultStore.ReadSealed()`、`void VaultStore.RestoreFile(string path)`、`string VaultStore.BackupDirectory`（公開）
  - `static void SealedFile.CheckKind(FileKind kind, ReadOnlySpan<byte> file)`：只看檔頭，不符丟 `SealedFileException`
- `Write` 的順序：內容與最新一份相同就不重寫；否則以 `AtomicFile` 寫入 `vault-<UTC 時間>.kwv`；**寫入成功後**才刪除早於 `passwordChangedAt` 的檔案，再只留 5 份。`folder` 不存在時丟 `DirectoryNotFoundException`，不自行建立（避免把沒掛載的磁碟寫成本機資料夾）；只建立自己的子資料夾。
- `RestoreFile`：先檢查檔頭，再沿用 `RestoreBackup` 的流程（舊檔改名保留、授權失效標記）；資料目錄不存在時建立。

- [ ] 測試（先失敗）：`寫入電腦名稱子資料夾`、`電腦名稱含不合法字元時替換`、`內容相同不重複寫`、`只留五份且不碰別人的檔案`（放入 `筆記.txt`、`vault-abc.kwv`、另一台電腦的子資料夾）、`變更主密碼後刪除較舊的檔案`、`寫入失敗時不刪舊檔`、`資料夾不存在時丟錯且不建立`、`在空白目錄從檔案還原後能以原密碼解鎖`、`還原後授權清空`、`選到匯出檔或隨便的檔案時拒絕且現有保管檔不變`、`選到目前的保管檔本身也不遺失資料`
- [ ] 確認失敗 → 實作 → 通過；Commit `feat(core): 另存備份與從檔案還原`

### Task 4: 另存備份的排程與畫面（App）

**Files:**
- Create: `src/Keywarden.App/BackupScheduler.cs`
- Modify: `VaultController.cs`、`Services.cs`（`IFilePicker` 加 `FolderAsync`、`OpenBackupAsync`）、`Views/{SettingsView,UnlockView,VaultView}.axaml(.cs)`、`App.axaml.cs`、`docs/manual.md`
- Test: `tests/Keywarden.Tests/BackupSchedulerTests.cs`、`SettingsViewTests.cs`、`UnlockViewTests.cs`

**Interfaces:**
- Consumes: Task 3
- Produces:
  - `VaultController.Saved` 事件（存檔、變更主密碼成功後）、`Task<byte[]> ReadSealedAsync()`（在 `_gate` 內讀，避免與置換檔案相撞）
  - `record BackupStatus(string Folder, DateTimeOffset? LastSuccess, string? Error)`
  - `sealed class BackupScheduler : IDisposable { IReadOnlyList<BackupStatus> Status; event Action? Changed; void Request(); Task AddAsync(string folder); void Remove(string folder); }`
- 決定：
  - 觸發：`Saved`、解鎖成功、加入位置；有失敗的位置時每小時重試。執行中再觸發只合併成一次。
  - 每個位置各自在背景執行，互不等待；同一位置前一次還沒結束就不重疊。結束程式不等它們。
  - 變更主密碼成功時記 `PasswordChangedAt`。
  - 拒絕加入：重複的資料夾、keywarden 自己的資料目錄或其下。
  - 有失敗時主視窗上方顯示一條提醒，附「查看」到設定頁；全部成功後自動消失。

- [ ] 測試（先失敗）：`存檔後每個位置都有最新檔案`、`一個位置失敗不影響其他位置`、`沒設定位置時不讀檔也不提醒`、`位置卡住時存檔上鎖與結束都不等待`、`連續存檔只補最後一次`、`失敗後一小時重試成功且提醒消失`、`離線時變更主密碼恢復後舊檔被刪`、`加入時立即備份並顯示結果`、`拒絕重複與資料目錄`、`移除位置不刪檔案`、`第一次啟動可從檔案還原`、`解鎖畫面可從檔案還原`
- [ ] 確認失敗 → 實作 → 通過；手冊「備份」一節改寫（位置、另存、換電腦還原、雲端版本紀錄的限制）
- [ ] 全套測試、截圖看過；Commit `feat(app): 另存備份位置`

### Task 5: 更新器（Core）

**Files:**
- Create: `src/Keywarden.Core/Update/{ReleaseFeed,Updater}.cs`（移植自 `../ai-usage-bar/src/AiUsageBar.Core/Update/`）
- Test: `tests/Keywarden.Tests/UpdaterTests.cs`、`ProtocolTests.cs`

**Interfaces:**
- Produces:
  - `record ReleaseAsset(Version Version, string Name, Uri Url, string Sha256)`；`ReleaseFeed.Parse(string json, Version current, string suffix)`，repo 改為 `KerryHuang/keywarden`
  - `abstract record UpdateCheck; UpToDate; Ready(Version Version, string Path, string Sha256); CheckFailed`
  - `Updater.CheckAsync(CancellationToken) : Task<UpdateCheck>`、`Updater.VerifyAsync(Ready) : Task<bool>`（安裝前重算雜湊）
- 與原版不同：回傳三種結果供手動檢查顯示；不需要 24 小時限制與隱藏標記（由使用者按）；已下載且雜湊相符的檔案不重抓。

- [ ] 測試（先失敗，以假的 `HttpMessageHandler`）：`較新版本才下載`、`草稿與預覽版忽略`、`雜湊不符或缺少時刪除檔案且不提示`、`下載網址不屬於本repo時拒絕`、`檔名含路徑時拒絕`、`連線失敗回報失敗`、`已下載過不重抓`、`安裝前檔案被換掉驗證失敗`
- [ ] 協定固定測試 `v0_1的訊息仍可讀寫`：把目前每種 `ClientMessage`、`ServerMessage` 的 JSON 存成 `tests/Keywarden.Tests/Fixtures/protocol-v1.json`，驗證能讀入，且重新寫出時既有欄位相同
- [ ] 確認失敗 → 實作 → 通過；Commit `feat(core): 檢查與下載新版`

### Task 6: 更新的畫面與安裝流程（App）

**Files:**
- Create: `src/Keywarden.App/UpdateInstaller.cs`、`src/Keywarden.App/UpdateService.cs`、`src/Keywarden.App/macOS/replace-app.sh`（移植）
- Modify: `Broker/BrokerService.cs`、`App.axaml.cs`、`Views/{SettingsView,VaultView,UnlockView}.axaml(.cs)`、`Program.cs`、`docs/manual.md`
- Test: `tests/Keywarden.Tests/UpdateServiceTests.cs`、`BrokerTests.cs`、`MainWindowTests.cs`

**Interfaces:**
- Consumes: Task 5
- Produces:
  - `UpdateInstaller.ForCurrentInstall(string baseDirectory) : UpdateInstaller?`（Windows 看 `unins000.exe`，macOS 看 `.app`；其他為 null）
  - `UpdateService { UpdateCheck? State; Task CheckAsync(); Task<string?> InstallAsync(); event Action? Changed; }`，`InstallAsync` 回傳不能安裝的原因
  - `BrokerService.TryPause() : bool`：沒有等待核准或執行中的要求才成功，成功後新要求以「正在更新」拒絕；`Resume()`
- 決定：
  - 啟動 1 分鐘後查一次，之後每 6 小時；非安裝位置執行時不查，設定頁寫明原因。
  - 安裝順序：檢查未存的編輯 → `TryPause` → `VerifyAsync` → 啟動安裝程式 → 走既有的 `Exit()`。啟動失敗就 `Resume` 並顯示錯誤。
  - App 執行期間持有具名 mutex `keywarden-running`，供安裝程式判斷是否已結束。
  - 啟動參數 `--updated=<版本>`／`--update-failed` 決定重開後顯示的訊息；啟動時刪除 `kw.old-*.exe` 與下載檔。

- [ ] 測試（先失敗）：`備妥後顯示更新列與系統匣項目`、`有程式執行中時說明原因且不安裝`、`編輯中不安裝`、`安裝檔被換掉時不安裝`、`啟動安裝失敗時恢復接受要求`、`暫停期間新要求被拒絕`、`手動檢查顯示已是最新版或失敗原因`、`背景檢查失敗不顯示`、`非安裝位置不連網`
- [ ] 確認失敗 → 實作 → 通過；手冊加「安裝與更新」「隱私」兩節
- [ ] 全套測試、截圖看過；Commit `feat(app): 由使用者安裝更新`

### Task 7: 安裝檔

**Files:**
- Create: `installer/keywarden.iss`、`installer/ChineseTraditional.isl`（複製）、`scripts/package-windows.ps1`、`scripts/package-macos.sh`、`scripts/test-windows-installer.ps1`、`scripts/test-macos-update.sh`
- Modify: `Directory.Build.props`（0.2.0）、`README.md`、`docs/manual.md`

- 決定：
  - 新的 `AppId`；`DefaultDirName={localappdata}\Programs\keywarden`；語言含繁中與英文；檔名 `keywarden-<版本>-win-x64-setup.exe`、`keywarden-<版本>-macos-arm64.dmg`
  - 不用 `taskkill`。`PrepareToInstall` 等 mutex `keywarden-running` 消失，最多 30 秒；逾時回傳「請先結束 keywarden」並中止
  - `CloseApplications=no`；`kw.exe` 先改名為 `kw.old-<時間>.exe` 再放新檔；安裝失敗時改回來
  - `/RELAUNCH=1` 時不論成敗都重開，並帶 `--updated` 或 `--update-failed`
  - 解除安裝：移除開機啟動；不刪 `%LOCALAPPDATA%\keywarden` 的資料，手冊寫明
  - 編譯參數 `/DTestBuild` 使用另一個 `AppId`、不建立開始功能表項目，可在本機裝到暫存目錄測試

- [ ] **先問使用者**能否在本機安裝 Inno Setup；不同意就只在 CI 驗證，並在帳本標明本機未驗證
- [ ] `test-windows-installer.ps1` 以測試版驗證：全新安裝、`kw mcp` 執行中覆蓋安裝且舊的 `kw` 仍能向新版列出帳密、App 沒結束時中止且舊版完好、中途失敗後 `kw.exe` 與 App 都還能執行、解除安裝後資料仍在
- [ ] PowerShell 5.1 語法檢查、`bash -n`；Commit `build: Windows 與 macOS 安裝檔`

### Task 8: 驗收、審查與公開

**Files:**
- Create: `.github/workflows/build.yml`（移植自 ai-usage-bar）、`LICENSE`（MIT，與 ai-usage-bar 相同）
- Modify: `C:\Work\projects\README.md` 狀態、`docs/superpowers/specs/2026-12-29-keywarden-design.md`（標明第 2 節已由新設計取代的項目）

- [ ] 全套測試、弱點掃描、Windows 打包、實機流程（既有兩份腳本，加上語言切換與另存備份到暫存目錄）
- [ ] 跨家族整分支審查一次，Critical／Important 以 TDD 修一輪
- [ ] gitleaks 掃整個歷史
- [ ] **停下來問使用者**：合併 main、建立公開 repo 並推送
- [ ] CI 在 Windows 與 macOS 全綠後，**再問一次**才推 `v0.2.0` 標籤
- [ ] 使用者裝上 v0.2.0 後，發一個修訂版驗證實際更新
