#!/usr/bin/env bash
# Builds the signed apt repository served at https://sesway.com/apt from .deb files.
#   apt-repo.sh DEB_DIR OUTPUT_DIR
# The signing key comes from APT_SIGNING_KEY (an armored private key). The public half is
# packaging/linux/sesway-archive-keyring.asc; the script refuses a key that does not match it.
set -euo pipefail
debs=$(realpath "$1") output=$(realpath -m "$2")
root=$(cd "$(dirname "$0")/.." && pwd)
: "${APT_SIGNING_KEY:?APT_SIGNING_KEY is not set}"
export GNUPGHOME=$(mktemp -d)
trap 'rm -rf "$GNUPGHOME"' EXIT
# A key pasted into the GitHub secret form can lose the empty line after the BEGIN line or gain
# carriage returns; gpg then reports "invalid armor header". Put the key back into armor shape.
key=$(printf '%s\n' "$APT_SIGNING_KEY" | tr -d '\r' | awk '
  /^-----BEGIN PGP/ { print; begin = 1; next }
  begin { begin = 0; if ($0 != "" && $0 !~ /^[A-Za-z-]+: /) print "" }
  { print }')
gpg --batch --quiet --import <<<"$key"
expected=$(gpg --batch --with-colons --show-keys "$root/packaging/linux/sesway-archive-keyring.asc" | awk -F: '/^fpr/{print $10; exit}')
gpg --batch --with-colons --list-secret-keys "$expected" >/dev/null || { echo "APT_SIGNING_KEY does not match the published key" >&2; exit 1; }

rm -rf "$output"
pool=$output/pool/main/s/sesway dist=$output/dists/stable
architectures="amd64 arm64"
install -d "$pool"
shopt -s nullglob
for file in "$debs"/sesway_*_amd64.deb "$debs"/sesway_*_arm64.deb; do install -m 644 "$file" "$pool/"; done
indexes=()
for arch in $architectures; do
  install -d "$dist/main/binary-$arch"
  (cd "$output" && dpkg-scanpackages --multiversion --arch "$arch" pool > "dists/stable/main/binary-$arch/Packages")
  gzip -9nk "$dist/main/binary-$arch/Packages"
  indexes+=("main/binary-$arch/Packages" "main/binary-$arch/Packages.gz")
done

{
  echo "Origin: Sesway"
  echo "Label: Sesway"
  echo "Suite: stable"
  echo "Codename: stable"
  echo "Architectures: $architectures"
  echo "Components: main"
  echo "Description: Sesway packages"
  echo "Date: $(LC_ALL=C date -Ru)"
  for sum in MD5Sum:md5sum SHA256:sha256sum; do
    echo "${sum%%:*}:"
    (cd "$dist" && for file in "${indexes[@]}"; do
      printf ' %s %16d %s\n' "$(${sum#*:} "$file" | cut -d' ' -f1)" "$(stat -c%s "$file")" "$file"
    done)
  done
} > "$dist/Release"
gpg --batch --yes --local-user "$expected" --clearsign -o "$dist/InRelease" "$dist/Release"
gpg --batch --yes --local-user "$expected" -abs -o "$dist/Release.gpg" "$dist/Release"
gpg --dearmor < "$root/packaging/linux/sesway-archive-keyring.asc" > "$output/sesway-archive-keyring.gpg"
install -m 644 "$root/packaging/linux/sesway-archive-keyring.asc" "$output/sesway-archive-keyring.asc"
install -m 644 "$root/packaging/linux/sesway.sources" "$output/sesway.sources"
echo "apt repository: $(ls "$pool" | wc -l) package(s) in $output"
