#!/bin/bash
# Builds "ExamShield Student.app". Usage: ./build.sh [exam-url] [exit-code]
set -euo pipefail
cd "$(dirname "$0")"
URL="${1:-https://examshield.nalexustechnologies.com/candidate/}"
CODE="${2:-SHIELD-EXIT}"
APP="build/ExamShield Student.app"
rm -rf "$APP"; mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
xcrun swiftc -O -target "$(uname -m)-apple-macos13" -o "$APP/Contents/MacOS/ExamShieldStudent" ExamShieldStudent.swift -framework AppKit -framework WebKit
cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleName</key><string>ExamShield Student</string>
  <key>CFBundleDisplayName</key><string>ExamShield Student</string>
  <key>CFBundleIdentifier</key><string>com.examshield.student</string>
  <key>CFBundleExecutable</key><string>ExamShieldStudent</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>1.0</string>
  <key>CFBundleVersion</key><string>1</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>LSMinimumSystemVersion</key><string>13.0</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>ExamShieldURL</key><string>${URL}</string>
  <key>ExamShieldExitCode</key><string>${CODE}</string>
</dict></plist>
PLIST
[ -f AppIcon.icns ] && cp AppIcon.icns "$APP/Contents/Resources/"
codesign --force --deep -s - "$APP"
echo "Built $APP"
