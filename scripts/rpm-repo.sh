#!/usr/bin/env bash
# Builds the signed dnf repository served at https://sesway.com/rpm from .rpm files.
#   rpm-repo.sh RPM_DIR OUTPUT_DIR
# Uses the same key as the apt repository (APT_SIGNING_KEY, see signing-key.sh). Each package is
# signed (dnf gpgcheck) and so is repodata/repomd.xml (dnf repo_gpgcheck).
set -euo pipefail
rpms=$(realpath "$1") output=$(realpath -m "$2")
root=$(cd "$(dirname "$0")/.." && pwd)
source "$root/scripts/signing-key.sh"

rm -rf "$output"
install -d "$output"
shopt -s nullglob
for file in "$rpms"/sesway-*.x86_64.rpm "$rpms"/sesway-*.aarch64.rpm; do install -m 644 "$file" "$output/"; done
packages=("$output"/*.rpm)
if (( ${#packages[@]} )); then
  rpmsign --addsign --define "_gpg_name $expected" --define "_gpg_path $GNUPGHOME" "${packages[@]}" >/dev/null
  # Check each signature with only the published key, as dnf on Fedora would.
  check=$(mktemp -d)
  rpmkeys --dbpath "$check" --import "$root/packaging/linux/sesway-archive-keyring.asc"
  for file in "${packages[@]}"; do rpmkeys --dbpath "$check" --checksig "$file" | grep -q ': digests signatures OK$' || { rpmkeys --dbpath "$check" -Kv "$file" >&2; exit 1; }; done
  rm -rf "$check"
fi
createrepo_c --quiet --no-database --general-compress-type=gz "$output"
gpg --batch --yes --local-user "$expected" --armor --detach-sign -o "$output/repodata/repomd.xml.asc" "$output/repodata/repomd.xml"
install -m 644 "$root/packaging/linux/sesway-archive-keyring.asc" "$output/RPM-GPG-KEY-sesway"
install -m 644 "$root/packaging/linux/sesway.repo" "$output/sesway.repo"
echo "dnf repository: ${#packages[@]} package(s) in $output"
