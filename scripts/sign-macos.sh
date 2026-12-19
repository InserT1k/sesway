#!/usr/bin/env bash
# Ad-hoc signs Sesway.app with the hardened runtime: nested libraries first, then the bundle
# with packaging/macos/Sesway.entitlements. Usage: scripts/sign-macos.sh APP_BUNDLE
set -euo pipefail
app=$1
root=$(cd "$(dirname "$0")/.." && pwd)
codesign --force --deep --sign - "$app"
codesign --force --options runtime --entitlements "$root/packaging/macos/Sesway.entitlements" --sign - "$app"
codesign --verify --deep --strict --verbose=2 "$app"
