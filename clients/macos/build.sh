#!/bin/bash
# Usage: bash clients/macos/build.sh [exam-url] [output-directory]
set -euo pipefail
cd "$(dirname "$0")"
url="${1:-https://examshield.nalexustechnologies.com/candidate/}"
output="${2:-$PWD/build}"
app="$output/ExamShield Student.app"
if [[ -e "$app" ]]; then
    printf 'Choose an empty output directory. An app already exists at %s\n' "$app" >&2
    exit 1
fi
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
compiler_cache="$(mktemp -d)"
xcrun swiftc -O -module-cache-path "$compiler_cache" -target "${EXAMSHIELD_ARCH:-$(uname -m)}-apple-macos13" \
    -o "$app/Contents/MacOS/ExamShieldStudent" ExamShieldStudent.swift LocalJournal.swift -framework AppKit -framework WebKit -framework Security -framework AutomaticAssessmentConfiguration -framework Vision -framework IOKit -framework CryptoKit
cp Info.plist "$app/Contents/Info.plist"
plutil -replace ExamShieldURL -string "$url" "$app/Contents/Info.plist"
if [[ -n "${EXAMSHIELD_KIOSK_EXIT_CODE:-}" || "${EXAMSHIELD_KIOSK:-}" == "1" ]]; then
    plutil -replace ExamShieldKiosk -bool YES "$app/Contents/Info.plist"
fi
if [[ -n "${EXAMSHIELD_KIOSK_EXIT_CODE:-}" ]]; then
    plutil -insert ExamShieldExitCode -string "$EXAMSHIELD_KIOSK_EXIT_CODE" "$app/Contents/Info.plist"
fi
cp AppIcon.icns "$app/Contents/Resources/"
sign_args=(--force --sign "${EXAMSHIELD_SIGNING_IDENTITY:--}")
if [[ -n "${EXAMSHIELD_MANAGED_ENTITLEMENTS:-}" ]]; then
    : "${EXAMSHIELD_SIGNING_IDENTITY:?An authorized Apple signing identity is required}"
    : "${EXAMSHIELD_MANAGED_PROFILE:?An approved provisioning profile is required}"
    [[ -z "${EXAMSHIELD_KIOSK_EXIT_CODE:-}" ]]
    plutil -insert ExamShieldManagedAssessment -bool YES "$app/Contents/Info.plist"
    cp "$EXAMSHIELD_MANAGED_PROFILE" "$app/Contents/embedded.provisionprofile"
    sign_args+=(--options runtime --entitlements "$EXAMSHIELD_MANAGED_ENTITLEMENTS")
fi
codesign "${sign_args[@]}" "$app"
codesign --verify --strict "$app"
printf 'Built %s\n' "$app"
