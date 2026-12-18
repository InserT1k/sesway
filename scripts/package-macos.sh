#!/usr/bin/env bash
# Builds the macOS disk image from a `dotnet build src/Sesway.Mac -c Release` app bundle:
#   Sesway-VERSION-macos.dmg   universal Sesway.app (Apple Silicon and Intel) + Applications link
# Sesway has no paid Apple developer account, so the app gets an ad-hoc signature (required
# on Apple Silicon) and is not notarised; the first start needs "Open Anyway" (see the readme).
# Usage: scripts/package-macos.sh VERSION APP_BUNDLE OUTPUT_DIR
set -euo pipefail
version=$1 app=$(cd "$2" && pwd) output=$3
root=$(cd "$(dirname "$0")/.." && pwd)
[[ $version =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "Expected MAJOR.MINOR.PATCH" >&2; exit 1; }
contents=$app/Contents
for need in MacOS/Sesway Resources/web/index.html Resources/web/vendor/xterm.js Resources/licenses/LICENSE.txt \
    Resources/licenses/dotnet-license.txt Resources/AppIcon.icns; do
  [[ -f $contents/$need ]] || { echo "Incomplete app bundle: $need is missing" >&2; find "$contents" -maxdepth 2 >&2; exit 1; }
done
[[ $(/usr/libexec/PlistBuddy -c 'Print :CFBundleShortVersionString' "$contents/Info.plist") == "$version" ]] \
  || { echo "Bundle version does not match $version" >&2; exit 1; }
# Both architectures in the main executable.
lipo -archs "$contents/MacOS/Sesway" | grep -q arm64 && lipo -archs "$contents/MacOS/Sesway" | grep -q x86_64 \
  || { echo "Sesway is not a universal binary" >&2; exit 1; }
mkdir -p "$output"
output=$(cd "$output" && pwd)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

stage=$work/Sesway
mkdir -p "$stage"
ditto "$app" "$stage/Sesway.app"
xattr -cr "$stage/Sesway.app"
# Ad-hoc signature: nested code first, then the bundle, so the seal covers every file.
find "$stage/Sesway.app/Contents" -type f \( -name '*.dylib' -o -perm -u+x \) -print0 \
  | while IFS= read -r -d '' file; do
      if file -b "$file" | grep -q Mach-O; then codesign --force --sign - --timestamp=none "$file"; fi
    done
codesign --force --sign - --timestamp=none "$stage/Sesway.app"
codesign --verify --deep --strict --verbose=2 "$stage/Sesway.app"
ln -s /Applications "$stage/Applications"
cp "$root/packaging/macos/Read me first.txt" "$stage/"

dmg=$output/Sesway-$version-macos.dmg
rm -f "$dmg"
hdiutil create -volname "Sesway $version" -srcfolder "$stage" -fs HFS+ -format UDZO -imagekey zlib-level=9 -ov "$dmg"
hdiutil verify "$dmg"
(cd "$output" && shasum -a 256 "$(basename "$dmg")" > SHA256SUMS-macos.txt)
echo "dmg=$dmg" >> "${GITHUB_OUTPUT:-/dev/null}"
