#!/usr/bin/env bash
# Offline fixture. Debian 13 x64, openssh-server, .NET 10 SDK, Docker with debian:trixie-slim cached.
set -euo pipefail
cd "$(dirname "$0")/.."
dotnet build tests/UiHost -c Release --no-restore
umask 077
tmp=$(mktemp -d)
net=hd-qa-${tmp##*.}
ids=()
cleanup() {
    for id in "${ids[@]}"; do docker rm -f "$id" >/dev/null || true; done
    docker network rm "$net" >/dev/null || true
    rm -rf "$tmp"
}
docker network create --internal "$net" >/dev/null
trap cleanup EXIT
cp -r tests/UiHost/bin/Release/net10.0 "$tmp/qa"
cd "$tmp"
sdk=$(dirname "$(readlink -f "$(command -v dotnet)")")
mkdir -p runtime/shared
cp "$sdk/dotnet" runtime/
cp -r "$sdk/host" runtime/
cp -r "$sdk/shared/Microsoft.NETCore.App" runtime/shared/
ssh-keygen -t ed25519 -N '' -q -f qa/client
for n in inside gateway; do
    mkdir -p "$n"/{usr/sbin,usr/lib/openssh,usr/lib/x86_64-linux-gnu,run/sshd,fixture}
    cp /usr/sbin/sshd "$n/usr/sbin/"
    cp /usr/lib/openssh/sshd-* "$n/usr/lib/openssh/"
    ldd /usr/sbin/sshd /usr/lib/openssh/sshd-* | awk '/=> \//{print $3}' | sort -u | xargs cp -L -t "$n/usr/lib/x86_64-linux-gnu/"
    ssh-keygen -t ed25519 -N '' -q -f "$n/fixture/host"
    cp qa/client.pub "$n/fixture/authorized"
    cat > "$n/fixture/config" <<'CONFIG'
Port 2222
HostKey /fixture/host
PidFile /fixture/pid
AuthenticationMethods publickey
AuthorizedKeysFile /fixture/authorized
PermitRootLogin prohibit-password
PasswordAuthentication no
AllowTcpForwarding local
PermitOpen inside:2222
Subsystem sftp internal-sftp
CONFIG
    id=$(docker create --pull=never --network "$net" --network-alias "$n" debian:trixie-slim sh -ec '
        echo "sshd:x:999:999:SSH:/run/sshd:/bin/false" >> /etc/passwd
        sed -i "s/^root:[^:]*:/root:*:/" /etc/shadow
        chown -R 0:0 /run/sshd /fixture
        chmod 755 /run/sshd
        exec /usr/sbin/sshd -D -e -f /fixture/config')
    ids+=("$id")
    docker cp "$n/." "$id:/"
    docker start "$id" >/dev/null
done
docker cp qa "$id:/qa"
docker cp runtime "$id:/runtime"
pin() { ssh-keygen -lf "$1/fixture/host.pub" | cut -d' ' -f2; }
docker exec -w /qa -e DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 "$id" /runtime/dotnet UiHost.dll --bastion "$(pin gateway)" "$(pin inside)"

# Optional test using a trusted, locally cached Debian 13 sudo package.
if [[ -n "${HOSTDESK_SUDO_DEB:-}" ]]; then
    dpkg-deb -x "$HOSTDESK_SUDO_DEB" sudo-payload
    mkdir -p sudo-payload/usr/lib/x86_64-linux-gnu
    cp -L /usr/lib/x86_64-linux-gnu/libapparmor.so.1 sudo-payload/usr/lib/x86_64-linux-gnu/
    cp -L /usr/bin/python3 sudo-payload/usr/bin/python3
    cp -r /usr/lib/python3.13 sudo-payload/usr/lib/
    cp /usr/bin/ps sudo-payload/usr/bin/
    ldd /usr/bin/python3 /usr/bin/ps | awk '/=> \//{print $3}' | sort -u | xargs cp -L -t sudo-payload/usr/lib/x86_64-linux-gnu/
    docker cp sudo-payload/. "$id:/"
    docker exec "$id" sh -ec '
        chown 0:0 /etc /usr /usr/bin /usr/lib /usr/libexec
        chown -R 0:0 /usr/bin/sudo /usr/libexec/sudo /etc/sudo* /etc/pam.d/sudo
        chmod 4755 /usr/bin/sudo
        chmod 755 /fixture
        chmod 644 /fixture/authorized
        useradd -m -g users operator
        head -c 16 /dev/urandom | od -An -tx1 | tr -d " \n" > /qa/credential
        chmod 600 /qa/credential
        printf "operator:%s\n" "$(cat /qa/credential)" | chpasswd
        echo "operator ALL=(root) /usr/bin/id -u, /usr/bin/python3" > /etc/sudoers.d/qa
        echo "operator ALL=(root) NOPASSWD: /usr/bin/ps" >>/etc/sudoers.d/qa
        chmod 440 /etc/sudoers.d/qa
        mkdir -p /srv/qa
        echo example >/srv/qa/data.txt
        chmod 600 /srv/qa/data.txt
        ln -s /etc/hostdesk.conf /srv/qa/alias
        chmod 755 /srv/qa
        echo value=1 >/etc/hostdesk.conf
        chmod 600 /etc/hostdesk.conf'
    docker exec "$id" /usr/bin/python3 -I -c 'import hashlib,json,os,shutil,stat,subprocess,sys,tempfile,zipfile'
    docker exec -w /qa -e DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 "$id" /runtime/dotnet UiHost.dll --sudo "$(pin gateway)"
fi
