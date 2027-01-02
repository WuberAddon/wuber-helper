#!/bin/bash
# Builds "Wuber Helper.app" in app/WuberHelper.Mac/dist. Usage: build.sh [osx-arm64|osx-x64]
set -euo pipefail
cd "$(dirname "$0")"
rid="${1:-osx-arm64}"
app="dist/Wuber Helper.app"
rm -rf "$app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
dotnet publish WuberHelper.Mac.csproj -c Release -r "$rid" --self-contained -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o "$app/Contents/MacOS"
version="$("$app/Contents/MacOS/WuberHelper" --version)"

icons="$(mktemp -d)/wuber.iconset"
mkdir -p "$icons"
logo=../msix/Assets/Square150x150Logo.png # the largest logo in this repository; the ICO is 32 px
for s in 16 32 128 256; do
  sips -s format png -z $s $s "$logo" --out "$icons/icon_${s}x${s}.png" >/dev/null
  sips -s format png -z $((s * 2)) $((s * 2)) "$logo" --out "$icons/icon_${s}x${s}@2x.png" >/dev/null
done
iconutil -c icns "$icons" -o "$app/Contents/Resources/wuber.icns"

cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleIdentifier</key><string>io.wuber.helper</string>
  <key>CFBundleName</key><string>Wuber Helper</string>
  <key>CFBundleExecutable</key><string>WuberHelper</string>
  <key>CFBundleIconFile</key><string>wuber</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>$version</string>
  <key>CFBundleVersion</key><string>$version</string>
  <key>LSMinimumSystemVersion</key><string>14.0</string>
  <key>LSUIElement</key><true/>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSRemovableVolumesUsageDescription</key><string>Wuber Helper reads and writes the Wuber addon's files when World of Warcraft is on an external disk.</string>
</dict>
</plist>
PLIST
# Signed for this Mac only. To give the app to others, sign it with a Developer ID and notarize it.
codesign --force --deep --sign - "$app"
codesign --verify --deep --strict "$app"
echo "Built $app $version ($rid)"
