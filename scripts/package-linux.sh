#!/usr/bin/env bash
# Builds the Linux packages from a `dotnet publish src/Sesway.Linux` folder:
#   sesway-VERSION-linux-RID.tar.gz  portable folder, run ./sesway
#   sesway_VERSION_ARCH.deb          installs to /opt/sesway with a menu entry
# Usage: scripts/package-linux.sh VERSION PUBLISH_DIR OUTPUT_DIR [x64|arm64]
set -euo pipefail
version=$1 publish=$(realpath "$2") output=$(realpath -m "$3") rid=${4:-x64}
case $rid in x64) arch=amd64 ;; arm64) arch=arm64 ;; *) echo "Expected x64 or arm64" >&2; exit 1 ;; esac
root=$(cd "$(dirname "$0")/.." && pwd)
[[ $version =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "Expected MAJOR.MINOR.PATCH" >&2; exit 1; }
[[ -x $publish/sesway && -f $publish/web/index.html && -f $publish/licenses/LICENSE.txt ]] || { echo "Incomplete publish folder" >&2; exit 1; }
mkdir -p "$output"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

# Portable archive: the published folder plus the desktop file and icons.
portable=$work/sesway-$version-linux-$rid
cp -a "$publish" "$portable"
mkdir -p "$portable/share"
cp "$root/packaging/linux/com.sesway.Sesway.desktop" "$portable/share/"
cp "$root/docs/brand/sesway-mark.svg" "$portable/share/com.sesway.Sesway.svg"
tar --owner=0 --group=0 --sort=name --mtime='2026-01-01' -C "$work" -czf "$output/sesway-$version-linux-$rid.tar.gz" "sesway-$version-linux-$rid"

# Debian package.
deb=$work/deb
install -d "$deb/DEBIAN" "$deb/opt/sesway" "$deb/usr/bin" "$deb/usr/share/applications" \
  "$deb/usr/share/icons/hicolor/scalable/apps" "$deb/usr/share/icons/hicolor/256x256/apps" "$deb/usr/share/doc/sesway"
cp -a "$publish/." "$deb/opt/sesway/"
ln -s /opt/sesway/sesway "$deb/usr/bin/sesway"
install -m 644 "$root/packaging/linux/com.sesway.Sesway.desktop" "$deb/usr/share/applications/"
install -m 644 "$root/docs/brand/sesway-mark.svg" "$deb/usr/share/icons/hicolor/scalable/apps/com.sesway.Sesway.svg"
install -m 644 "$root/docs/brand/sesway-256.png" "$deb/usr/share/icons/hicolor/256x256/apps/com.sesway.Sesway.png"
install -m 644 "$root/LICENSE" "$deb/usr/share/doc/sesway/copyright"
install -d "$deb/etc/apparmor.d"
install -m 644 "$root/packaging/linux/apparmor-sesway" "$deb/etc/apparmor.d/sesway"
# The apt repository on sesway.com, so a .deb installed by hand also gets updates through apt.
install -d "$deb/etc/apt/sources.list.d" "$deb/usr/share/keyrings"
install -m 644 "$root/packaging/linux/sesway.sources" "$deb/etc/apt/sources.list.d/sesway.sources"
gpg --dearmor < "$root/packaging/linux/sesway-archive-keyring.asc" > "$deb/usr/share/keyrings/sesway-archive-keyring.gpg"
chmod 644 "$deb/usr/share/keyrings/sesway-archive-keyring.gpg"
find "$deb/opt/sesway" -type d -exec chmod 755 {} + ; find "$deb/opt/sesway" -type f -exec chmod 644 {} + ; chmod 755 "$deb/opt/sesway/sesway"
size=$(du -sk "$deb" | cut -f1)
cat > "$deb/DEBIAN/control" <<CONTROL
Package: sesway
Version: $version
Architecture: $arch
Maintainer: Dmytro Kulish <64252942+InserT1k@users.noreply.github.com>
Installed-Size: $size
Depends: libc6 (>= 2.35), libgtk-4-1 (>= 4.10), libwebkitgtk-6.0-4, libsecret-1-0, libssl3 | libssl3t64, libicu74 | libicu76 | libicu72
Recommends: openssh-client, gnome-keyring | kwalletmanager, freerdp3-x11 | remmina
Section: net
Priority: optional
Homepage: https://sesway.com
Description: SSH, SFTP, RDP and PowerShell sessions in one window
 Sesway keeps server profiles, opens SSH terminals with SFTP, Docker and
 Kubernetes tools, and starts RDP sessions in the system RDP client.
CONTROL
printf '%s\n' /etc/apparmor.d/sesway /etc/apt/sources.list.d/sesway.sources > "$deb/DEBIAN/conffiles"
cat > "$deb/DEBIAN/postinst" <<'POSTINST'
#!/bin/sh
set -e
if [ "$1" = configure ] && command -v apparmor_parser >/dev/null 2>&1 && [ -d /sys/kernel/security/apparmor ]; then
  apparmor_parser -r -T -W /etc/apparmor.d/sesway || true
fi
POSTINST
cat > "$deb/DEBIAN/postrm" <<'POSTRM'
#!/bin/sh
set -e
if [ "$1" = remove ] || [ "$1" = purge ]; then
  if command -v apparmor_parser >/dev/null 2>&1 && [ -d /sys/kernel/security/apparmor ]; then
    printf 'profile sesway {}\n' | apparmor_parser -R >/dev/null 2>&1 || true
  fi
fi
POSTRM
chmod 755 "$deb/DEBIAN/postinst" "$deb/DEBIAN/postrm"
dpkg-deb --root-owner-group --build "$deb" "$output/sesway_${version}_${arch}.deb" >/dev/null
(cd "$output" && sha256sum "sesway-$version-linux-$rid.tar.gz" "sesway_${version}_${arch}.deb" > "SHA256SUMS-linux-$rid.txt")
echo "$output/sesway-$version-linux-$rid.tar.gz"
echo "$output/sesway_${version}_${arch}.deb"
