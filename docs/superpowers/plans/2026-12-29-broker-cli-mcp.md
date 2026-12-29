# keywarden 計畫二：核准、kw 與 MCP

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

> 使用者 2026-12-29 指示「直接做到完」後撰寫，**未經使用者審閱**；設計已核准。

**Goal:** 程式與 AI 經桌面程式核准後使用帳密，但拿不到密碼。

**Architecture:** `kw`（命令列與 stdio MCP server）經限同一使用者的 named pipe 向 App 提出要求。App 解析帳密、比對授權、顯示核准視窗、啟動目標程式、遮蔽輸出後轉回。密碼不會出現在任何 pipe 訊息中。

**Tech Stack:** 同計畫一，另加 ModelContextProtocol 2.5.0

**Spec:** `docs/superpowers/specs/2026-12-29-keywarden-design.md` 第 4、6、7 節與第 10 節第 3 至 7 項

## Global Constraints

- 計畫一的限制全部適用。
- 沒有核准或授權時，不得啟動任何程序；任何錯誤路徑都視為拒絕。
- 協定中不存在能回傳密碼或帳號的訊息。
- 核准逾時 2 分鐘；允許按鈕在視窗出現 1 秒後才能按；「允許 1 小時」為 60 分鐘。
- keywarden 自己的結束碼：2 用法錯誤、120 App 未執行、121 上鎖、122 拒絕、123 逾時、124 找不到或不只一筆、125 要求無效或無法啟動。

## Review Focus

1. 目標程式結束後，留在背景的子程序仍握著 stdout：`kw` 應在 2 秒內結束，不能卡住（Task 3）。
2. Windows 的 `.cmd`／`.bat`：參數含 `" % & | < > ^ !` 或換行時拒絕，否則執行內容會與核准畫面不同（Task 3）。
3. 參數含換行或 Unicode 方向控制字元：核准視窗要顯示成可見的跳脫字元（Task 4）。
4. 核准視窗開著時呼叫端中斷：視窗關閉，不啟動程序（Task 4）。
5. 計畫一建立的保管檔沒有授權欄位：仍能開啟（Task 1）。

### Task 1：授權與紀錄的資料

**Files:** Create `src/Keywarden.Core/Broker/UseRequest.cs`；Modify `VaultData.cs`、`VaultStore.cs`、`SealedFile.cs`、`EncryptedExport.cs`；Test `AuthorizationTests.cs`、`AuditTests.cs`

**Produces:**

```csharp
public sealed record UseRequest(string EntryId, string Name, string Environment, string Host, string Account,
    string Executable, ImmutableArray<string> Arguments, string WorkingDirectory, ImmutableSortedDictionary<string, string> Variables)
{ public string Key { get; } }                                 // 全部欄位的 canonical JSON
public sealed record StandingAuthorization(string Id, UseRequest Request, DateTimeOffset CreatedAt);
public enum UseOutcome { Allowed, AllowedForHour, UsedAuthorization, Denied, TimedOut, Failed }
public sealed record AuditRecord(DateTimeOffset At, string Source, UseRequest Request, UseOutcome Outcome, int? ExitCode);
// VaultData：ImmutableArray<StandingAuthorization> Authorizations { get; init; } = [];
//            VaultData Authorize(UseRequest request, DateTimeOffset at); VaultData Revoke(string id); bool IsAuthorized(UseRequest request);
// VaultSession：IReadOnlyList<AuditRecord> ReadAudit(); void AppendAudit(AuditRecord record);
```

- [ ] 測試：`沒有授權欄位的舊檔可開啟`、`任一欄位不同就不算已授權`、`只換密碼仍有效`、`主機帳號環境變更後失效`、`每次都要核准的環境不能授權且既有授權無效`、`帳密內容與核准當時不同不能授權`、`環境改名不會遺失其他授權`、`刪除帳密一併刪除授權`、`匯出不含授權`、`紀錄加密且目錄中找不到明文`、`紀錄保留90天`、`變更主密碼後紀錄仍可讀`、`紀錄檔損壞時改名保留並重新開始`。
- [ ] 確認失敗 → 實作 → 通過 → `feat(core): 授權與使用紀錄`。紀錄存於 `audit.kwa`，識別碼 `KWA1`，用同一把資料金鑰。

### Task 2：協定與輸出遮蔽

**Files:** Create `src/Keywarden.Core/Broker/Protocol.cs`、`OutputMasker.cs`；Test `ProtocolTests.cs`、`OutputMaskerTests.cs`

**Produces:**

```csharp
public abstract record ClientMessage;  // ListCredentials(string? Environment)；RunCommand(string Credential, string Executable, string[] Arguments, string WorkingDirectory, Dictionary<string,string> Variables, Dictionary<string,string> CallerEnvironment, string Source)
public abstract record ServerMessage;  // CredentialList(CredentialInfo[] Items)；Output(bool Error, byte[] Data)；Exited(int Code)；Failed(BrokerError Error, string Message)
public sealed record CredentialInfo(string Id, string Name, string Environment, string Host, string Description);
public enum BrokerError { NotRunning = 120, Locked = 121, Denied = 122, TimedOut = 123, NotFound = 124, Invalid = 125 }
public static class Wire { Task WriteAsync<T>(Stream, T, CancellationToken); Task<T?> ReadAsync<T>(Stream, CancellationToken); string PipeName(string directory); }  // int32 長度＋JSON，上限 4 MB
public sealed class OutputMasker(string secret) { public byte[] Push(ReadOnlySpan<byte> data); public byte[] Finish(); }
```

- [ ] 測試：`訊息往返`、`超過上限的長度拒絕`、`連線中斷回傳Null`、`整段與逐byte輸入的遮蔽結果相同`、`只有開頭相同時原樣輸出`、`重疊前綴`（`aab` 對 `aaab`）、`UTF16輸出也遮蔽`、`中文密碼`、`空密碼不改動輸出`。
- [ ] 確認失敗 → 實作 → 通過 → `feat(core): 協定與輸出遮蔽`

### Task 3：啟動目標程式

**Files:** Create `src/Keywarden.App/Broker/CommandRunner.cs`、`tests/FakeTool/`；Test `CommandRunnerTests.cs`

**Produces:** `static string CommandRunner.Resolve(string executable, string workingDirectory, IReadOnlyDictionary<string,string> environment)`；`Task<int> RunAsync(UseRequest request, string password, IReadOnlyDictionary<string,string> callerEnvironment, Func<bool, byte[], Task> output, CancellationToken)`；錯誤拋 `CommandException`

- [ ] 測試：`從呼叫端的PATH找到執行檔`、`含路徑時以工作目錄解析`、`找不到時拋錯`、`只放入指定變數且沿用呼叫端環境`、`參數原樣傳遞`（空白、引號、中文、空字串）、`結束碼原樣回傳`、`輸出中的密碼已遮蔽`、`標準輸入立即結束`、`取消時結束整組程序`、`背景子程序握住輸出時仍會結束`、`批次檔參數含特殊字元時拒絕`。
- [ ] 確認失敗 → 實作 → 通過 → `feat(app): 啟動目標程式`

### Task 4：核准流程與 IPC 伺服端

**Files:** Create `src/Keywarden.App/Broker/BrokerService.cs`、`PipeServer.cs`、`Views/ApprovalWindow.axaml(.cs)`；Modify `VaultController.cs`、`App.axaml.cs`；Test `BrokerTests.cs`、`ApprovalWindowTests.cs`

**Produces:** `VaultController.AccessAsync()`（已解鎖用現有 session；上鎖且已記住時暫時開啟，用完清除；否則 null）；`enum ApprovalAnswer { Deny, Once, Hour, TimedOut }`；`interface IApprover { Task<ApprovalAnswer> AskAsync(ApprovalRequest, CancellationToken); Task<bool> RequestUnlockAsync(string source, CancellationToken); }`；`BrokerService.HandleAsync(ClientMessage, Func<ServerMessage, Task>, CancellationToken)`、`Grants`、`RevokeAllGrants()`

- [ ] 測試：`拒絕逾時與未解鎖時都不啟動`、`允許一次後再次要求仍詢問`、`允許一小時內相同要求不詢問而59分與61分結果不同`、`參數目錄變數不同時重新詢問`、`每次都要核准的環境不提供一小時`、`事先授權在上鎖時仍可執行且主畫面維持上鎖`、`撤銷後重新詢問`、`任何回應都不含密碼與帳號`、`名稱對到多筆時列出識別碼`、`上鎖且未記住時查詢回報已上鎖`、`中斷時關閉核准視窗`、`多個要求依序詢問`、`核准視窗預設焦點在拒絕且1秒後才能允許`、`特殊字元顯示為跳脫字元`、`經真實pipe執行一次`。
- [ ] 確認失敗 → 實作 → 通過 → `feat(app): 核准流程`

### Task 5：紀錄與授權畫面

**Files:** Create `Views/AuditView`、`Views/AuthorizationView`；Modify `VaultView`；Test `AuditViewTests.cs`

- [ ] 測試：`紀錄新到舊顯示結果`、`允許過的紀錄可轉成事先授權`（先確認，並說明腳本內容改變仍會放行）、`每次都要核准的環境不顯示授權按鈕`、`可撤銷單筆與全部`。
- [ ] 確認失敗 → 實作 → 通過 → 截圖檢查 → `feat(app): 使用紀錄與授權畫面`

### Task 6：kw 與 MCP

**Files:** Create `src/Keywarden.Cli/`（`Program.cs`、`CommandLine.cs`、`BrokerClient.cs`、`McpTools.cs`）；Test `CommandLineTests.cs`、`CliEndToEndTests.cs`

- [ ] 測試：`解析list與run`、`run缺少分隔符時顯示用法`、`set欄位錯誤時拒絕`、`App未執行時exit120`、`輸出與結束碼原樣傳回`、`MCP列出兩個工具且查詢不含帳號`、`MCP執行回傳遮蔽後輸出`、`MCP輸出超過100KB時截斷並註明`。端對端測試啟動真實 `kw` 程序，伺服端用自動回答的核准者。
- [ ] 確認失敗 → 實作 → 通過 → `feat(cli): kw 與 MCP server`

### Task 7：打包、文件與驗收

- [ ] 兩個平台的打包都放入 `kw`；手冊加入 `kw` 與 MCP 設定、設計第 7.5 節的限制、AI 帳號建議唯讀低權限。
- [ ] 完整測試、弱點掃描、Windows 打包版實際操作：`kw list`、`kw run` 核准與拒絕、MCP 握手。
- [ ] 整條分支跨家族審查，修正 Critical 與 Important。
