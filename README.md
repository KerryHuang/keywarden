# keywarden

加密的帳密儲存器，依「名稱 × 環境」管理主機、帳號與密碼。Windows 與 macOS（Apple 晶片）可用。

- 所有欄位都加密保存（AES-256-GCM，主密碼以 Argon2id 推導）
- 可把解鎖金鑰存進 Windows 認證管理員或 macOS 鑰匙圈，之後按一下就解鎖
- 閒置、電腦鎖定或睡眠時自動上鎖；複製的密碼 30 秒後從剪貼簿清掉
- 匯出加密檔在兩台電腦之間搬移，也支援 CSV

讓程式與 AI 經核准後使用帳密的功能（`kw` 與 MCP）尚未完成，設計見 `docs/superpowers/specs/`。

## 建置

需要 .NET 10 以上的 SDK。

```
dotnet test
pwsh scripts/publish-windows.ps1     # artifacts\win-x64\Keywarden.exe
bash scripts/create-macos-app.sh     # artifacts/Keywarden.app，要在 Mac 上執行
```

操作說明見 [docs/manual.md](docs/manual.md)。
