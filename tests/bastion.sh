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
