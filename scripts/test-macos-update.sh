#!/bin/bash
# CI 用：以打包好的 dmg 實際走一次更新，再測換不成時會保留舊版。
set -euo pipefail
[ "${CI:-}" = true ] || { echo "只在 CI 執行" >&2; exit 1; }
cd "$(dirname "$0")/.."
bash scripts/test-replace-app.sh

pass() { echo "通過：$1"; }
fail() { echo "失敗：$1" >&2; exit 1; }
running() { pgrep -f "$1/Contents/MacOS/Keywarden $2" > /dev/null; }

work=$(cd "$(mktemp -d)" && pwd -P)
app="$work/Keywarden.app"
mkdir -p "$app/Contents/MacOS" "$work/update"
touch "$app/old"
cp artifacts/*.dmg "$work/update/"

# 由 launchd 執行，和「開機時啟動」一樣：主程式結束後，launchd 會收掉同群組的程序
label=local.keywarden.update-test
cat > "$work/job.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0"><dict>
  <key>Label</key><string>$label</string>
  <key>ProgramArguments</key><array>
    <string>$PWD/tests/Keywarden.Tests/bin/Debug/net10.0/Keywarden.Tests</string>
    <string>--filter-method</string><string>*以真實安裝檔開始更新</string>
  </array>
  <key>EnvironmentVariables</key><dict>
    <key>DOTNET_ROOT</key><string>${DOTNET_ROOT:-}</string>
    <key>KEYWARDEN_UPDATE_FILE</key><string>$(ls "$work"/update/*.dmg)</string>
    <key>KEYWARDEN_UPDATE_APP</key><string>$app/Contents/MacOS</string>
  </dict>
  <key>StandardOutPath</key><string>$work/job.log</string>
  <key>StandardErrorPath</key><string>$work/job.log</string>
  <key>RunAtLoad</key><true/>
</dict></plist>
PLIST
launchctl bootstrap "gui/$(id -u)" "$work/job.plist"
trap 'cat "$work/job.log"; launchctl bootout "gui/$(id -u)/$label" 2> /dev/null || true' EXIT
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)
for _ in $(seq 60); do running "$app" "--updated=$version" && break; sleep 1; done
running "$app" "--updated=$version" || fail '更新後自動重開並帶上版本'
pass '更新後自動重開並帶上版本'
[ ! -e "$app/old" ] || fail '已換成新版'
[ -x "$app/Contents/MacOS/kw" ] || fail '新版包含 kw'
codesign --verify --deep --strict "$app"
pass '已換成新版且簽章有效'
sleep 2
[ ! -e "$app.old" ] || fail '舊版已清除'
[ ! -e "$work/.Keywarden.app.new" ] || fail '暫存的新版已清除'
! mount | grep -q "$work" || fail 'dmg 已卸載'
pass '沒有留下暫存檔'
pkill -f "$app/Contents/MacOS/Keywarden"
sleep 2

if bash src/Keywarden.App/macOS/replace-app.sh 999999 "$work/不存在.app" "$app"; then fail '沒有新版時要回報失敗'; fi
sleep 5
running "$app" --update-failed || fail '換不成時重開舊版並說明'
pass '換不成時保留並重開舊版'
pkill -f "$app/Contents/MacOS/Keywarden"
