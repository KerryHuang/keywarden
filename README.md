# keywarden

加密的帳密儲存器，依「名稱 × 環境」管理主機、帳號與密碼。Windows 與 macOS（Apple 晶片）可用。

- 所有欄位都加密保存（AES-256-GCM，主密碼以 Argon2id 推導）
- 可把解鎖金鑰存進 Windows 認證管理員或 macOS 鑰匙圈，之後按一下就解鎖
- 閒置、電腦鎖定或睡眠時自動上鎖；複製的密碼 30 秒後從剪貼簿清掉
- 匯出加密檔在兩台電腦之間搬移，也支援 CSV
- 可另存備份到其他資料夾，例如會同步到雲端的資料夾
- 淺色與深色、中文與英文；有新版時提示，由使用者按下才安裝
- 程式用 `kw run`、AI 用 MCP 使用帳密：在桌面核准後，由 keywarden 啟動目標程式，密碼不會交給呼叫端

```
kw list
kw run 資料庫/Staging -- dotnet run --project Report
```

## 安裝

從 [Releases](https://github.com/KerryHuang/keywarden/releases) 下載：Windows 用 `-win-x64-setup.exe`，Mac 用 `-macos-arm64.dmg`。沒有付費簽章，第一次開啟時系統會警告，處理方式見[手冊](docs/manual.md)。

## 建置

需要 .NET 10 以上的 SDK。

```
dotnet test
pwsh scripts/publish-windows.ps1     # artifacts\win-x64\Keywarden.exe 與 kw.exe
pwsh scripts/package-windows.ps1     # 安裝檔，另需 Inno Setup 6
bash scripts/create-macos-app.sh     # artifacts/Keywarden.app，要在 Mac 上執行
bash scripts/package-macos.sh        # dmg，要在 Mac 上執行
```

操作說明見 [docs/manual.md](docs/manual.md)。
