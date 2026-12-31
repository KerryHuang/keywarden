#!/bin/bash
# 在 Mac（Apple 晶片）上建置 artifacts/Keywarden.app。需要 .NET 10 以上的 SDK。
set -euo pipefail

[ "$(uname)" = Darwin ] || { echo "這支腳本只能在 macOS 執行" >&2; exit 1; }
cd "$(dirname "$0")/.."

out=artifacts/osx-arm64
app=artifacts/Keywarden.app
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)
[ -n "$version" ] || { echo "讀不到版本號" >&2; exit 1; }

rm -rf "$out" "$out-kw" "$app"
dotnet publish src/Keywarden.App -c Release -r osx-arm64 --self-contained -p:DebugType=none -o "$out"
# kw 發布成單一檔案：兩個程式的相依套件版本不同，放同一個資料夾會互相覆蓋
dotnet publish src/Keywarden.Cli -c Release -r osx-arm64 --self-contained -p:PublishSingleFile=true -p:DebugType=none -o "$out-kw"
cp "$out-kw/kw" "$out/"
swiftc -O -emit-library -target arm64-apple-macos14.0 src/Keywarden.App/macOS/touchid.swift -o "$out/libkeywarden-touchid.dylib"

mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
cp -R "$out/" "$app/Contents/MacOS/"
sed "s/VERSION_PLACEHOLDER/$version/g" src/Keywarden.App/macOS/Info.plist > "$app/Contents/Info.plist"

iconset=$(mktemp -d)/app.iconset
mkdir "$iconset"
for s in 16 32 128 256; do
  sips -z $s $s src/Keywarden.App/Assets/app.png --out "$iconset/icon_${s}x${s}.png" > /dev/null
  sips -z $((s * 2)) $((s * 2)) src/Keywarden.App/Assets/app.png --out "$iconset/icon_${s}x${s}@2x.png" > /dev/null
done
iconutil -c icns "$iconset" -o "$app/Contents/Resources/app.icns"
rm -rf "$(dirname "$iconset")"

# 沒有 Developer ID，用本機（ad-hoc）簽章；Apple 晶片不執行未簽章的程式
codesign --force --deep --sign - "$app"
codesign --verify --deep --strict "$app"
echo "完成：$app"
