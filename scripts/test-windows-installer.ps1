# 實際安裝、更新、失敗還原與解除安裝。預設用 -test 安裝檔裝到暫存目錄，可在自己的電腦上跑；正式的安裝檔只在 CI 測。
# 會開啟 keywarden 視窗。需要先執行 package-windows.ps1 -TestBuild 與 dotnet build。
param([string]$Setup)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$root = Split-Path -Parent $PSScriptRoot
if (-not $Setup) { $Setup = (Get-ChildItem (Join-Path $root 'artifacts\keywarden-*-setup-test.exe') | Sort-Object LastWriteTime | Select-Object -Last 1).FullName }
if (-not $Setup) { throw '找不到安裝檔，請先執行 package-windows.ps1 -TestBuild' }
$Setup = (Resolve-Path $Setup).Path
if ($Setup -notmatch '-test\.exe$' -and $env:CI -ne 'true') { throw '正式的安裝檔只在 CI 測，避免動到自己的安裝' }
$mutex = $null
if ([Threading.Mutex]::TryOpenExisting('keywarden-running', [ref]$mutex)) { $mutex.Dispose(); throw '請先結束執行中的 keywarden' }

$work = Join-Path ([IO.Path]::GetTempPath()) "keywarden-setup-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
$app = "$work\app"; $exe = "$app\Keywarden.exe"; $password = 'fake password 123'
New-Item -ItemType Directory $work | Out-Null
$env:KEYWARDEN_HOME = "$work\home" # 不碰真實的保管檔與金鑰
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
function Get-Run { if (Test-Path $run) { (Get-Item $run).GetValue('Keywarden') } } # 全新的電腦可能連機碼都沒有
$runBefore = Get-Run

function Assert($ok, $what) { if (-not $ok) { throw "失敗：$what" }; Write-Output "通過：$what" }
# 不用 -Wait 也不接輸出：那會連它啟動的程式一起等，例如安裝後重開的 keywarden
function Invoke-Only($file, [string[]]$arguments) {
    $p = Start-Process $file $arguments -PassThru -WindowStyle Hidden; $null = $p.Handle
    if (-not $p.WaitForExit(120000)) { $p.Kill(); throw "$file 沒有結束" }
    $p.ExitCode
}
function Invoke-Setup([string[]]$extra = @()) { Invoke-Only $Setup (@('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/DIR=`"$app`"", "/LOG=`"$work\setup.log`"") + $extra) }
function Get-App { @(Get-Process Keywarden -ErrorAction Ignore | Where-Object { $_.Path -eq $exe }) }
function Stop-App { Get-App | ForEach-Object { $_.Kill(); $_.WaitForExit() } }
function Wait-For($condition, $what) { for ($i = 0; $i -lt 300; $i++) { $r = & $condition; if ($r) { return $r }; Start-Sleep -Milliseconds 100 }; throw "等不到：$what" }

$A = [Windows.Automation.AutomationElement]; $T = [Windows.Automation.TreeScope]
function Find-El($id) {
    foreach ($p in Get-App) {
        foreach ($w in $A::RootElement.FindAll($T::Children, (New-Object Windows.Automation.PropertyCondition($A::ProcessIdProperty, $p.Id)))) {
            $e = $w.FindFirst($T::Descendants, (New-Object Windows.Automation.PropertyCondition($A::AutomationIdProperty, $id))); if ($e) { return $e }
        }
    }
}
function Wait-El($id) { Wait-For { Find-El $id } $id }
function Click-El($id) { (Wait-El $id).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }
function Set-El($id, $text) { (Wait-El $id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($text) }

function Start-Mcp {
    $i = New-Object Diagnostics.ProcessStartInfo("$app\kw.exe", 'mcp'); $i.UseShellExecute = $false; $i.CreateNoWindow = $true
    $i.RedirectStandardInput = $true; $i.RedirectStandardOutput = $true; $i.StandardOutputEncoding = [Text.Encoding]::UTF8
    $p = [Diagnostics.Process]::Start($i)
    $p.StandardInput.WriteLine('{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}')
    $null = $p.StandardOutput.ReadLine()
    $p.StandardInput.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
    $p
}
function Read-List($p) {
    $p.StandardInput.WriteLine('{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"list_credentials","arguments":{}}}')
    $line = $p.StandardOutput.ReadLineAsync()
    if (-not $line.Wait(15000)) { throw 'kw mcp 沒有回應' }
    # 協定錯誤、工具錯誤或不是這次的回應都不算成功
    $reply = $line.Result | ConvertFrom-Json
    $reply.id -eq 2 -and $reply.result -and -not $reply.result.isError -and $reply.result.content[0].text
}
# 等檔案被移走又重新出現時立刻占住，讓安裝程式刪不掉它
Add-Type 'public static class Blocker { static System.IO.FileStream held; public static bool Held { get { return held != null; } }
  public static void Start(string path) { var t = new System.Threading.Thread(() => {
    while (System.IO.File.Exists(path)) System.Threading.Thread.Sleep(1);
    while (held == null) try { held = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read); } catch (System.IO.IOException) { System.Threading.Thread.Sleep(1); } });
    t.IsBackground = true; t.Start(); }
  public static void Stop() { if (held != null) held.Dispose(); held = null; } }'
function Get-Old { @(Get-ChildItem $app -Directory -Filter 'old-*') }
function Get-Hashes {
    $sha = [Security.Cryptography.SHA256]::Create()
    Get-ChildItem $app -File | Where-Object Name -notlike 'unins*' | ForEach-Object { "$($_.Name) $([BitConverter]::ToString($sha.ComputeHash([IO.File]::ReadAllBytes($_.FullName))))" }
}

$mcp = $null
try {
    Assert ((Invoke-Setup) -eq 0) '全新安裝'
    Assert ((Test-Path $exe) -and (Test-Path "$app\kw.exe") -and (Test-Path "$app\unins000.exe")) '程式、kw 與解除安裝程式都在'
    Assert ((Get-Run) -eq $runBefore) '安裝不會動到開機啟動設定'
    Set-Content "$app\mine.txt" 'x'

    Start-Process $exe
    Set-El PasswordInput $password; Set-El RepeatInput $password; Click-El SubmitButton
    $null = Wait-El SearchInput
    $mcp = Start-Mcp
    Assert (Read-List $mcp) '安裝後的 kw 能連到 keywarden'

    $before = Get-Hashes
    $first = (Get-App)[0].Id
    Assert ((Invoke-Setup) -eq 7) 'keywarden 沒結束時中止安裝'
    Assert ((Get-App)[0].Id -eq $first -and -not (Compare-Object $before (Get-Hashes))) '舊版仍在執行且檔案完好'

    # 更新：由程式本身的方式啟動安裝檔，keywarden 結束後才開始安裝。前後是同一版，所以先改掉一個檔案，才看得出真的換過
    Set-Content "$app\createdump.exe" 'old'
    $env:KEYWARDEN_UPDATE_FILE = $Setup; $env:KEYWARDEN_UPDATE_APP = $app
    $code = Invoke-Only (Join-Path $root 'tests\Keywarden.Tests\bin\Debug\net10.0\Keywarden.Tests.exe') @('--filter-method', '*以真實安裝檔開始更新')
    Assert ($code -eq 0) '以程式本身的方式開始更新'
    Start-Sleep 2
    Assert ((Get-App)[0].Id -eq $first -and @(Get-Process 'keywarden-*-setup*' -ErrorAction Ignore).Count -gt 0) '安裝程式等待期間不強制關閉 keywarden'
    Stop-App
    $null = Wait-For { (Get-App).Count -eq 1 -and (Get-App)[0].Id -ne $first } '更新後自動重開'
    Assert ((Wait-El NoticeText).Current.Name -match '已更新到|Updated to' -and (Wait-El PasswordInput)) '重開後停在上鎖畫面並說明已更新'
    Assert (-not (Compare-Object $before (Get-Hashes))) '檔案確實換成安裝檔裡的內容'
    Assert (-not $mcp.HasExited) '更新時沒有關掉使用中的 kw'
    Assert (Test-Path "$app\mine.txt") '不動資料夾裡的其他檔案'
    Set-El PasswordInput $password; Click-El SubmitButton
    $null = Wait-El SearchInput
    Assert (Read-List $mcp) '更新前就在執行的 kw 仍能向新版查詢'
    $mcp.StandardInput.Close(); if (-not $mcp.WaitForExit(5000)) { $mcp.Kill() }
    Stop-App

    # 裝到一半失敗：用資料夾擋住清單中的一個檔案
    Remove-Item "$app\createdump.exe"
    New-Item -ItemType Directory "$app\createdump.exe\x" | Out-Null
    $before = Get-Hashes
    Assert ((Invoke-Setup '/RELAUNCH=1') -ne 0) '擋住檔案時安裝確實失敗'
    $notice = (Wait-El NoticeText).Current.Name
    Assert ($notice -notmatch '已更新到|Updated to') "失敗後重開舊版並說明：$notice"
    Assert (-not (Compare-Object $before (Get-Hashes))) '失敗後檔案全部還原'
    & "$app\kw.exe" list | Out-Null
    Assert ($LASTEXITCODE -eq 121) '還原後的 kw 能執行'
    $global:LASTEXITCODE = 0 # GitHub Actions 以它判斷整個步驟的成敗
    Assert ((Get-Old).Count -eq 0) '沒有留下換下來的舊檔'
    Stop-App

    # 失敗後連還原都不完整：舊檔要留著，重開的 keywarden 也不能清掉
    [Blocker]::Start("$app\Avalonia.Base.dll")
    Assert ((Invoke-Setup '/RELAUNCH=1') -ne 0 -and [Blocker]::Held) '還原時有檔案被占用'
    $null = Wait-El NoticeText
    Start-Sleep 1
    Assert ((Get-Old).Count -eq 1 -and (Test-Path "$((Get-Old)[0].FullName)\Avalonia.Base.dll")) '還原不完整時保留舊檔'
    [Blocker]::Stop()

    $p = Start-Process "$app\unins000.exe" '/VERYSILENT /SUPPRESSMSGBOXES' -PassThru -Wait
    Assert ((Test-Path $exe) -and (Get-App).Count -eq 1) '執行中不能解除安裝'
    Stop-App
    Remove-Item "$app\createdump.exe" -Recurse
    $p = Start-Process $Setup @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/DIR=`"$app`"", "/LOG=`"$work\setup.log`"") -PassThru -WindowStyle Hidden; $null = $p.Handle
    $held = $null
    while (-not $p.HasExited -and -not $held) { $null = [Threading.Mutex]::TryOpenExisting('keywarden-installing', [ref]$held) }
    if (-not $p.WaitForExit(120000)) { $p.Kill(); throw '安裝程式沒有結束' }
    Assert ($p.ExitCode -eq 0) '排除原因後可以重新安裝'
    Assert ($null -ne $held) '換檔期間安裝程式持有標記'
    $blocked = Start-Process $exe -PassThru; $null = $blocked.Handle # $held 還沒放開，等同安裝中
    Assert ($blocked.WaitForExit(20000) -and $blocked.ExitCode -eq 0) '換檔期間不能啟動 keywarden'
    $held.Dispose()
    Start-Process $exe
    $null = Wait-El PasswordInput
    Assert ((Get-Old).Count -eq 0) '安裝成功後清掉先前保留的舊檔'
    Stop-App
    $p = Start-Process "$app\unins000.exe" '/VERYSILENT /SUPPRESSMSGBOXES' -PassThru -Wait
    $null = Wait-For { -not (Test-Path $exe) } '解除安裝'
    Assert (Test-Path "$work\home\vault.kwv") '解除安裝後保管檔仍在'
    Assert (Test-Path "$app\mine.txt") '解除安裝不刪別人的檔案'
    if ($Setup -match '-test\.exe$') { Assert ((Get-Run) -eq $runBefore) '測試版不動開機啟動設定' }
    Write-Output '全部通過'
}
catch {
    if (Test-Path "$work\setup.log") { Get-Content "$work\setup.log" -Tail 25 }
    throw
}
finally {
    [Blocker]::Stop()
    if ($mcp -and -not $mcp.HasExited) { $mcp.Kill() }
    Stop-App
    if (Test-Path "$app\unins000.exe") { Start-Process "$app\unins000.exe" '/VERYSILENT /SUPPRESSMSGBOXES' -Wait; Start-Sleep 2 }
    Remove-Item $work -Recurse -Force -ErrorAction Continue
}
