# 帶出主機、產生密碼、最近刪除 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: superpowers:executing-plans。

**Goal:** 新增帳密時帶出主機、產生密碼；刪除改為保留 30 天、可復原。

**Architecture:** 最近刪除是 `VaultData` 內獨立的清單，既有查詢都只看 `Entries`，所以預設看不到。過期清除在 `VaultController` 解鎖與存檔時做。介面加第五個頁面與左側按鈕。

**Spec:** `docs/superpowers/specs/2026-12-30-recently-deleted-design.md`

## Global Constraints

- 保留 30 天；密碼 20 字元，符號只有 `-_.`，不用 `0O1lI`，頭尾是英數字
- 新屬性用 `init`、不放建構子；`export-win.kwx`、`protocol-v1.json` 不改
- 密碼不進 log、例外訊息、`ToString()`；測試只用假資料

## Review Focus

1. 刪除後復原，1 小時允許又生效（Task 1）
2. 刪除時正有要求等待核准：核准後不能啟動（Task 1）
3. 環境已刪除或改名後復原（Task 1）
4. 解鎖時清除過期項目但存檔失敗：仍能解鎖，項目不顯示（Task 1）
5. 打字途中名稱短暫符合另一筆：帶入的主機要跟著清掉（Task 2）

## Task 1：資料與授權

**Produces:** `DeletedEntry(CredentialEntry Entry, DateTimeOffset DeletedAt)`；`VaultData.Deleted`；`VaultData.Delete(string id, DateTimeOffset at)`、`Restore(string id, DateTimeOffset now)`、`Purge(string id)`、`PurgeExpired(DateTimeOffset now)`、`HostsFor(string name, string? environment)`；`PasswordGenerator.Create()`；`BrokerService` 撤銷不在 `Entries` 的允許

- [ ] 測試先行：設計「最近刪除」「資料與相容」「驗收」各項，看到失敗
- [ ] 實作，測試通過，提交 `feat(core): 最近刪除與密碼產生`

## Task 2：介面

**Produces:** `DeletedView`（頁面索引 4）、`VaultView.DeletedButton`、`UndoButton`；`EntryEditor.GenerateButton`、`HostInput` 改 `ComboBox`

- [ ] 測試先行：帶出主機五種情況、產生密碼、刪除後復原、永久刪除先確認、上鎖清空
- [ ] 實作、手冊、英文、截圖，提交 `feat(app): 帶出主機、產生密碼與最近刪除頁`

## 收尾

- [ ] 全套測試、Windows 實機、跨家族審查、PR 與 CI；給使用者看畫面，發布前再問
