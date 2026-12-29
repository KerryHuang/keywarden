# AGENTS.md

- 設計與取捨見 `docs/superpowers/specs/`；操作說明見 `docs/manual.md`。畫面或行為改了要一起更新。
- `src/Keywarden.Core` 不依賴 UI；`src/Keywarden.App` 是桌面程式，解鎖狀態只由 `VaultController` 管理。
- 測試：`dotnet test`。設 `KEYWARDEN_SCREENSHOTS=<目錄>` 會輸出各畫面截圖。
- 手動執行一律設 `KEYWARDEN_HOME=<暫存目錄>`，保管檔與系統金鑰中心的項目都會與真實資料分開。
- 絕對不做：讀取使用者真實的保管檔（`%LOCALAPPDATA%\keywarden`、`~/Library/Application Support/keywarden`）或系統金鑰中心的 `keywarden` 項目；把密碼、主密碼、金鑰寫進 log、例外訊息或 `ToString()`；解密失敗時改用空白資料。
- 檔案格式的相容性：`tests/Keywarden.Tests/Fixtures/export-win.kwx` 必須一直能開啟。格式要改就換識別碼，不改這個檔。
- 平台呼叫（`WindowsKeyStore`、`MacKeyStore`、`ScreenLockWatcher`）改了要在該平台實機跑測試。
