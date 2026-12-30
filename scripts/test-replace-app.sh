#!/bin/bash
# replace-app.sh 換檔失敗與還原的每條路徑。open 與 mv 用替身指令，不會啟動程式，Windows 的 Git Bash 也能跑。
set -euo pipefail
cd "$(dirname "$0")/.."
work=$(cd "$(mktemp -d)" && pwd -P)
trap 'rm -rf "$work"' EXIT
export WORK=$work REAL_MV=$(command -v mv)
mkdir "$work/bin"
# OPEN_FAIL：帶這個參數開頭時失敗。MV_FAIL：第幾次搬移失敗
cat > "$work/bin/open" <<'STUB'
#!/bin/bash
echo "$(cat "$1/v" 2> /dev/null) ${3%%=*}" >> "$WORK/opened" # 版本號由 test-macos-update.sh 驗證
[ -z "${OPEN_FAIL:-}" ] || [[ $3 != "$OPEN_FAIL"* ]]
STUB
cat > "$work/bin/mv" <<'STUB'
#!/bin/bash
echo x >> "$WORK/moves"
[[ " ${MV_FAIL:-} " != *" $(wc -l < "$WORK/moves" | tr -d ' ') "* ]] && exec "$REAL_MV" "$@"
exit 1
STUB
chmod +x "$work/bin/"*

# 用法：check <說明> <結束碼> <目標的版本> <剩下的項目> <開啟紀錄>；環境變數決定哪一步失敗
check() {
  rm -rf "$work/dir" "$work/opened" "$work/moves"; mkdir -p "$work/dir/K.app" "$work/dir/new.app"
  echo old > "$work/dir/K.app/v"; echo new > "$work/dir/new.app/v"
  local code=0
  PATH="$work/bin:$PATH" bash src/Keywarden.App/macOS/replace-app.sh 999999 "$work/dir/new.app" "$work/dir/K.app" || code=$?
  local got="$code|$(cat "$work/dir/K.app/v" 2> /dev/null)|$(ls "$work/dir" | tr '\n' ' ')|$(tr '\n' ';' < "$work/opened")"
  [ "$got" = "$2|$3|$4|$5" ] || { echo "失敗：$1：得到 $got" >&2; exit 1; }
  echo "通過：$1"
}
check '換成新版並清掉舊版' 0 new 'K.app ' 'new --updated;'
MV_FAIL=1 check '舊版搬不走時不動它' 1 old 'K.app new.app ' 'old --update-failed;'
MV_FAIL=2 check '新版搬不進去時搬回舊版' 1 old 'K.app new.app ' 'old --update-failed;'
OPEN_FAIL=--updated check '新版打不開時換回舊版' 1 old 'K.app ' 'new --updated;old --update-failed;'
OPEN_FAIL=--updated MV_FAIL=4 check '換回時搬不動就留下新版與舊版' 1 new 'K.app K.app.old ' 'new --updated;new --update-failed;'
