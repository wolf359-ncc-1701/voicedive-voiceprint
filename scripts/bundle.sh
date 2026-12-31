#!/bin/sh
# Builds VoiceDive.app into build/. Set SIGN_ID to choose a signing identity; a stable one keeps macOS permissions across rebuilds.
set -eu
cd "$(dirname "$0")/.."
swift build -c release --product VoiceDive
APP=build/VoiceDive.app
rm -rf "$APP"; mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp .build/release/VoiceDive "$APP/Contents/MacOS/VoiceDive"
strip -S -x "$APP/Contents/MacOS/VoiceDive" 2>/dev/null   # the names of folders on the Mac it was built on are nobody's business
cp LICENSE "$APP/Contents/Resources/"
cp THIRD_PARTY_NOTICES.md "$APP/Contents/Resources/"
# The icon is a layered one, so macOS lights it and follows the light, dark and clear looks. It can be edited in Icon Composer.
TMP=$(mktemp -d); trap 'rm -rf "$TMP"' EXIT
xcrun actool packaging/AppIcon.icon --compile "$APP/Contents/Resources" --app-icon AppIcon --platform macosx --minimum-deployment-target 26.0 --output-partial-info-plist "$TMP/icon.plist" --errors --output-format human-readable-text > "$TMP/log" || { cat "$TMP/log"; exit 1; }
[ -f "$APP/Contents/Resources/Assets.car" ] || { cat "$TMP/log"; echo "no icon was made"; exit 1; }
cat > "$APP/Contents/Info.plist" <<'P'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>CFBundleIdentifier</key><string>dev.voicedive.app</string>
<key>CFBundleName</key><string>VoiceDive</string>
<key>CFBundleExecutable</key><string>VoiceDive</string>
<key>CFBundleIconFile</key><string>AppIcon</string>
<key>CFBundleIconName</key><string>AppIcon</string>
<key>CFBundlePackageType</key><string>APPL</string>
<key>CFBundleShortVersionString</key><string>0.1.2</string>
<key>CFBundleVersion</key><string>1</string>
<key>CFBundleDevelopmentRegion</key><string>en</string>
<key>CFBundleLocalizations</key><array><string>en</string><string>zh-Hans</string></array>
<key>LSMinimumSystemVersion</key><string>26.0</string>
<key>LSApplicationCategoryType</key><string>public.app-category.productivity</string>
<key>LSUIElement</key><true/>
<key>NSHumanReadableCopyright</key><string>Copyright 2026 Kin Gao. PolyForm Noncommercial License 1.0.0.</string>
<key>NSMicrophoneUsageDescription</key><string>To hear you while a session is on. Speech is recognised on this Mac and recordings never leave it; the recognised text goes to the models on OpenRouter.</string>
<key>NSSpeechRecognitionUsageDescription</key><string>To turn what you say into text on this Mac.</string>
<key>NSAppleEventsUsageDescription</key><string>To change the system volume.</string>
</dict></plist>
P
mkdir -p "$APP/Contents/Resources/en.lproj" "$APP/Contents/Resources/zh-Hans.lproj"
echo '"CFBundleDisplayName" = "VoiceDive";' > "$APP/Contents/Resources/en.lproj/InfoPlist.strings"
cat > "$APP/Contents/Resources/zh-Hans.lproj/InfoPlist.strings" <<'P'
"CFBundleDisplayName" = "VoiceDive";
"NSMicrophoneUsageDescription" = "会话开启时听你说话，识别在本机完成，录音不上传；识别出的文字会发给 OpenRouter 上的模型。";
"NSSpeechRecognitionUsageDescription" = "在本机把你说的话转成文字。";
"NSAppleEventsUsageDescription" = "用来调节系统音量。";
P
plutil -lint -s "$APP"/Contents/Info.plist "$APP"/Contents/Resources/*.lproj/InfoPlist.strings
ID="${SIGN_ID:-$(security find-identity -v -p codesigning | awk '/Apple Development|Developer ID Application/ {print $2; exit}')}"
codesign --force --options runtime --entitlements packaging/VoiceDive.entitlements --sign "${ID:--}" "$APP"
codesign --verify --strict "$APP"
echo "built $APP"
