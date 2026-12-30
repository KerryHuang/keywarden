# 類別與中性清單介面：實作計畫

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 每筆帳密可標類別並依此篩選，介面改成左側選單加中性清單。

**Architecture:** 類別是 `CredentialEntry` 的選填屬性，選單與左側都由帳密整理出來，不另存清單。`Tabs` 保留為換頁容器但隱藏標題列，由左側按鈕改 `SelectedIndex`。樣式集中在 `App.axaml` 覆寫 FluentTheme。

**Tech Stack:** .NET 10、Avalonia 12.2.2、xUnit v3（`dotnet test`）

**Spec:** `docs/superpowers/specs/2026-12-30-category-and-ui-design.md`

## Global Constraints

- 舊保管檔、`export-win.kwx`、`protocol-v1.json` 不改內容且能讀；協定只新增欄位。
- 介面文字走 `T("…")`／`{l:T '…'}`，英文加在 `English.resx`；環境名稱經過 `EnvironmentNames`。
- 色碼、圓角 6、字級 14／12、預設寬 1160、最小寬 860、不足 1000 隱藏說明，照設計第 3 節。
- 不加介面套件與圖示字型。顯示密碼按住才顯示，刪除先確認，核准視窗不強調任何按鈕。

## Review Focus

1. 篩選中的類別因編輯或刪除而消失：回到全部，不留下空清單（Task 3）。
2. 類別只差大小寫：沿用既有寫法；改自己這筆的大小寫要能成功（Task 1）。
3. 匯入檔沒有類別：覆蓋不清掉原類別（Task 1）。
4. 很長的類別或很多類別：左側文字截斷、可捲動，下方四項仍看得到（Task 3）。
5. 切換語言或重建畫面：篩選與所在頁不出錯，密碼不外露（Task 3）。

### Task 1：類別的資料、CSV、協定與 `kw list`

**Files:** `src/Keywarden.Core/Vault/VaultData.cs`、`Transfer/CsvTransfer.cs`、`Transfer/ImportPlan.cs`、`Broker/Protocol.cs`、`src/Keywarden.App/Broker/BrokerService.cs`、`src/Keywarden.Cli/{Listing,McpTools}.cs`、對應測試

**Interfaces (Produces):**
- `CredentialEntry.Category { get; init; } = ""`、`CredentialInfo.Category { get; init; } = ""`
- `VaultData.Categories`：`IReadOnlyList<string>`，用到的類別，去重並排序，不含空白
- `VaultData.Search(string text, string? environment, string? category = null)`：`null` 全部，`""` 未分類

- [ ] 測試：缺 `Category` 的 JSON 可開啟且為 `""`；` sql ` 在已有 `SQL` 時存成 `SQL`；唯一一筆由 `sql` 改成 `SQL` 會改掉；三種條件同時生效；搜尋找得到類別；改類別後 `IsAuthorized` 仍為真
- [ ] 測試：CSV 往返含類別；六欄舊標題可匯入；覆蓋時空白類別保留原值，有值就取代
- [ ] 測試：`Listing.Format` 標題與內容的第五欄是類別，前四欄不變；`protocol-v1.json` 仍通過
- [ ] 執行 `dotnet test`，確認新測試失敗 → 實作 → 全過 → 提交 `feat(core): 帳密可以標上類別`

### Task 2：中性樣式

**Files:** `src/Keywarden.App/App.axaml`、`Views/*.axaml`（只調間距與樣式類別）

**Interfaces (Produces):** 筆刷 `WindowBrush`、`SideBrush`、`TextBrush`、`HintBrush`、`LineBrush`、`SelectedBrush`、`PrimaryBrush`、`PrimaryTextBrush`；`Button.icon`、`Button.nav`、`Button.nav.selected` 樣式

- [ ] 測試：兩種外觀下，文字／次要文字對視窗、左側、選取底色，以及主要按鈕字對底，對比都 ≥ 4.5
- [ ] 確認失敗 → 實作 → 全過 → 看 36 張截圖 → 提交 `feat(app): 改成中性配色`

### Task 3：左側選單、清單與編輯視窗

**Files:** 新增 `Views/NavItem.cs`；修改 `Views/VaultView.axaml(.cs)`、`EntryRow.cs`、`EntryEditor.axaml(.cs)`、`MainWindow.axaml`、`English.resx`、`docs/manual.md`、`tests/{Ui 輔助,MainWindowTests,LanguageViewTests,SettingsViewTests,Screenshots}`

**Interfaces:**
- `NavItem(string? Value, string Text, int Count, IBrush? Dot)`，`IsSelected` 會通知變更
- `VaultView`：`AllButton`、`CategoryNav`、`EnvironmentNav`（`ItemsControl`）、`AuditButton`、`AuthorizationButton`、`SettingsButton`、`LockButton`
- `EntryEditor(Services, CredentialEntry?, string? environment, string? category)`、`CategoryInput`（`ComboBox`，`IsEditable="True"`）

- [ ] 測試：點類別與環境同時篩選、再點取消、`AllButton` 清除兩者；從設定頁點類別會回到清單；數字不隨搜尋變；有未填類別才出現「未分類」
- [ ] 測試：自訂類別存檔後出現在左側與下一次編輯的選單；篩選中的類別消失後回到全部；新增時帶入目前類別
- [ ] 測試：每個圖示按鈕都有 `AutomationProperties.Name` 與提示；寬 860 時說明欄隱藏、1160 時顯示；30 個類別時 `LockButton` 仍在視窗內
- [ ] 確認失敗 → 實作 → 全過 → 看 860／1160、中英、深淺截圖 → 更新手冊 → 提交 `feat(app): 左側選單與類別篩選`

### 收尾

- [ ] 隔離資料夾實機走一次 Windows；跨家族審查整條分支並修正；推送、CI 全綠
- [ ] 請使用者看實際畫面；同意後改版號 0.3.0、合併，再問一次才推標籤
