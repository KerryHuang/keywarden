# 建置 Windows 發布版，預設到 artifacts\win-x64。需要 .NET 10 以上的 SDK。
param([string]$Name = 'win-x64')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "artifacts\$Name"

$kw = "$out-kw"

if (Get-Process Keywarden, kw -ErrorAction Ignore | Where-Object { $_.Path -and (Split-Path $_.Path) -eq $out }) { throw '請先結束 keywarden 再打包' }
# 只清內容、保留資料夾：有終端機停在裡面時，資料夾本身刪不掉
foreach ($folder in $out, $kw) { if (Test-Path $folder) { Get-ChildItem $folder -Force | Remove-Item -Recurse -Force } }
dotnet publish (Join-Path $root 'src\Keywarden.App') -c Release -r win-x64 --self-contained -p:DebugType=none -o $out
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
# kw 發布成單一檔案：兩個程式的相依套件版本不同，放同一個資料夾會互相覆蓋
dotnet publish (Join-Path $root 'src\Keywarden.Cli') -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:DebugType=none -o $kw
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Copy-Item (Join-Path $kw 'kw.exe') $out
Write-Output "完成：$out（Keywarden.exe、kw.exe）"
