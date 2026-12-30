# 建置 Windows 安裝程式到 artifacts\keywarden-<版本>-win-x64-setup.exe。需要 .NET 10 SDK 與 Inno Setup 6。
# -TestBuild 另外產生測試用的安裝檔（檔名結尾 -test），給 test-windows-installer.ps1 使用。
param([switch]$TestBuild)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version
if (-not $version) { throw '讀不到版本號' }

$iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw '找不到 Inno Setup 6：winget install JRSoftware.InnoSetup' }

# 不用 win-x64：那裡可能正開著
& (Join-Path $PSScriptRoot 'publish-windows.ps1') -Name setup
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$source = Join-Path $root 'artifacts\setup'
$list = Join-Path $root 'artifacts\setup-files.txt'
$names = @(Get-ChildItem $source -Recurse -File | ForEach-Object { $_.FullName.Substring($source.Length + 1) })
foreach ($needed in 'Keywarden.exe', 'kw.exe') { if ($names -notcontains $needed) { throw "發布資料夾缺少 $needed" } }
if ($names -match '[^\x20-\x7e]') { throw '檔名只能是 ASCII，安裝程式才讀得到清單' }
[IO.File]::WriteAllLines($list, [string[]]$names)

$builds = @(, @())
if ($TestBuild) { $builds += , @('/DTestBuild') }
foreach ($extra in $builds) {
    & $iscc /Qp "/DVersion=$version" "/DSource=$source" "/DFileList=$list" @extra (Join-Path $root 'installer\keywarden.iss')
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
Write-Output "完成：artifacts\keywarden-$version-win-x64-setup.exe"
