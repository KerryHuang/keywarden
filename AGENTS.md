# AGENTS.md

- 設計與取捨見 `docs/superpowers/specs/`；操作說明見 `docs/manual.md`。畫面或行為改了要一起更新。
- `src/Keywarden.Core` 不依賴 UI；`src/Keywarden.App` 是桌面程式，解鎖狀態只由 `VaultController` 管理，`Broker/` 處理程式與 AI 的要求；`src/Keywarden.Cli` 是 `kw` 與 MCP server，只轉送要求與輸出。
- 測試：`dotnet test`。設 `KEYWARDEN_SCREENSHOTS=<目錄>` 會輸出各畫面截圖。
- 手動執行一律設 `KEYWARDEN_HOME=<暫存目錄>`，保管檔與系統金鑰中心的項目都會與真實資料分開。
- 絕對不做：讀取使用者真實的保管檔（`%LOCALAPPDATA%\keywarden`、`~/Library/Application Support/keywarden`）或系統金鑰中心的 `keywarden` 項目；把密碼、主密碼、金鑰寫進 log、例外訊息或 `ToString()`；解密失敗時改用空白資料。
- `ServerMessage` 不得加入能攜帶帳號或密碼的欄位；沒有核准或授權的任何路徑都不能啟動程式。
- 檔案格式的相容性：`tests/Keywarden.Tests/Fixtures/export-win.kwx` 必須一直能開啟。格式要改就換識別碼，不改這個檔。
- 平台呼叫（`WindowsKeyStore`、`WindowsHelloKey`、`MacKeyStore`、`MacTouchKey`、`touchid.swift`、`ScreenLockWatcher`）改了要在該平台實機跑測試；Mac 的鑰匙圈測試要在桌面工作階段跑，SSH 會被系統拒絕。
- 介面文字：程式寫 `T("中文原文")`，XAML 寫 `{l:T '中文原文'}`，英文對照加在 `src/Keywarden.Core/Text/English.resx`；`LangTests` 會擋下漏翻。環境名稱顯示時一律經過 `EnvironmentNames`，存檔、協定與授權用原名。
- 更新時新舊版本會並存：協定只能新增欄位（`Fixtures/protocol-v1.json` 固定既有內容）；安裝檔的參數（`/RELAUNCH=1`、`--updated=`、`--update-failed`）、mutex 名稱（`keywarden-running`、`keywarden-installing`）與舊檔資料夾的 `unfinished` 標記不能改。
- 安裝檔改了要跑 `scripts/package-windows.ps1 -TestBuild` 與 `scripts/test-windows-installer.ps1`，後者裝到暫存目錄，不碰正式安裝；`replace-app.sh` 改了跑 `scripts/test-replace-app.sh`。發布前改 `Directory.Build.props` 的版本，標籤 `v<版本>` 要一致。
