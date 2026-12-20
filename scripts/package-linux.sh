#!/usr/bin/env bash
# Builds the Linux packages from a `dotnet publish src/Sesway.Linux` folder:
#   sesway-VERSION-linux-RID.tar.gz  portable folder, run ./sesway
#   sesway_VERSION_ARCH.deb          installs to /opt/sesway with a menu entry
#   sesway-VERSION-1.RPMARCH.rpm     the same for Fedora (dnf)
# Usage: scripts/package-linux.sh VERSION PUBLISH_DIR OUTPUT_DIR [x64|arm64]
set -euo pipefail
version=$1 publish=$(realpath "$2") output=$(realpath -m "$3") rid=${4:-x64}
case $rid in x64) arch=amd64 rpmarch=x86_64 ;; arm64) arch=arm64 rpmarch=aarch64 ;; *) echo "Expected x64 or arm64" >&2; exit 1 ;; esac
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
# .NET loads whichever ICU the system has (it probes libicuuc.so.50 to .255), but Debian and Ubuntu
# name the package after the ICU major version (libicu74 in Ubuntu 24.04, libicu76 in Debian 13,
# libicu78 in Ubuntu 26.04), with no common virtual package. So list a range ahead of today's
# releases: apt ignores names it does not know, and the next distribution keeps installing.
icu=$(seq 99 -1 70 | sed 's/^/libicu/' | paste -sd'|' | sed 's/|/ | /g')
cat > "$deb/DEBIAN/control" <<CONTROL
Package: sesway
Version: $version
Architecture: $arch
Maintainer: Dmytro Kulish <64252942+InserT1k@users.noreply.github.com>
Installed-Size: $size
Depends: libc6 (>= 2.35), libgtk-4-1 (>= 4.10), libwebkitgtk-6.0-4, libsecret-1-0, libssl3 | libssl3t64, $icu, libasound2t64 | libasound2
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

# RPM package for Fedora: the same files as the .deb, plus the dnf repository on sesway.com and its
# key URL (the file is the same one sesway.com/rpm serves, so installing over it creates no
# .rpmnew), so a package installed by hand also gets updates through dnf. No AppArmor there.
rpmroot=$work/rpmroot rpmtop=$work/rpmbuild
install -d "$rpmroot/opt" "$rpmroot/usr/bin" "$rpmroot/usr/share/doc" "$rpmroot/etc/yum.repos.d" "$rpmtop/SPECS"
cp -a "$deb/opt/sesway" "$rpmroot/opt/"
cp -a "$deb/usr/share/applications" "$deb/usr/share/icons" "$rpmroot/usr/share/"
cp -a "$deb/usr/share/doc/sesway" "$rpmroot/usr/share/doc/"
ln -s ../../opt/sesway/sesway "$rpmroot/usr/bin/sesway"
install -m 644 "$root/packaging/linux/sesway.repo" "$rpmroot/etc/yum.repos.d/sesway.repo"
cat > "$rpmtop/SPECS/sesway.spec" <<SPEC
Name: sesway
Version: $version
Release: 1
Summary: SSH, SFTP, RDP and PowerShell sessions in one window
License: GPL-3.0-or-later
URL: https://sesway.com
BuildArch: $rpmarch
AutoReqProv: no
Requires: gtk4 >= 4.10, webkitgtk6.0, libsecret, openssl-libs, libicu, glibc >= 2.35, alsa-lib
Recommends: openssh-clients, freerdp
Provides: sesway = $version-1
%description
Sesway keeps server profiles, opens SSH terminals with SFTP, Docker and
Kubernetes tools, and starts RDP sessions in the system RDP client.
%install
cp -a $rpmroot/. %{buildroot}/
%files
%defattr(-,root,root,-)
/opt/sesway
/usr/bin/sesway
/usr/share/applications/com.sesway.Sesway.desktop
/usr/share/icons/hicolor/scalable/apps/com.sesway.Sesway.svg
/usr/share/icons/hicolor/256x256/apps/com.sesway.Sesway.png
%license /usr/share/doc/sesway/copyright
%config(noreplace) /etc/yum.repos.d/sesway.repo
SPEC
# The publish folder is final: no stripping, debug packages or build-id links (they would break the
# single-file host), and the payload is not recompressed by the build host's defaults but by zstd.
rpmbuild -bb --quiet --target "$rpmarch" \
  --define "_topdir $rpmtop" --define "debug_package %{nil}" --define "__os_install_post %{nil}" \
  --define "_build_id_links none" --define "_binary_payload w19.zstdio" \
  --define "_rpmfilename %%{NAME}-%%{VERSION}-%%{RELEASE}.%%{ARCH}.rpm" \
  --define "_buildhost sesway" \
  "$rpmtop/SPECS/sesway.spec" >/dev/null
rpmfile=sesway-$version-1.$rpmarch.rpm
install -m 644 "$rpmtop/RPMS/$rpmfile" "$output/$rpmfile"

(cd "$output" && sha256sum "sesway-$version-linux-$rid.tar.gz" "sesway_${version}_${arch}.deb" "$rpmfile" > "SHA256SUMS-linux-$rid.txt")
echo "$output/sesway-$version-linux-$rid.tar.gz"
echo "$output/sesway_${version}_${arch}.deb"
echo "$output/$rpmfile"
