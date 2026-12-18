#!/bin/bash
# Debian/Ubuntu. Arguments: action, account, SSH_CONNECTION, Ed25519 public key, web policy.
main() {
set -euo pipefail
export PATH=/usr/sbin:/usr/bin:/sbin:/bin LC_ALL=C
umask 077
cd /
die() { printf 'sesway:%s\n' "$1" >&2; exit 1; }
[[ $# == 5 ]] || die platform
action=$1 account=$2 connection=$3 public=$4 web=$5
[[ $EUID == 0 && -f /etc/debian_version ]] || die platform
[[ $account =~ ^[a-z_][a-z0-9_-]{0,30}$ && $account != root ]] || die account
exec 9>/run/sesway-linux.lock
flock -n 9 || die pending
base=/var/lib/sesway-guard
timer=/etc/systemd/system/sesway-guard.timer
unit=/etc/systemd/system/sesway-guard.service
drop=/etc/ssh/sshd_config.d/00-sesway.conf
# Left by releases named HostDesk: an applied policy or a trial still in progress.
legacy_drop=/etc/ssh/sshd_config.d/00-hostdesk.conf legacy_base=/var/lib/hostdesk-guard
if [[ $action == create ]]; then
    [[ ! -e $base ]] || die pending
    [[ $public =~ ^ssh-ed25519\ [A-Za-z0-9+/]{68}$ ]] || die publicKey
    ! getent passwd "$account" >/dev/null || die account
    ! getent group "$account" >/dev/null || die account
    home=/home/$account
    [[ ! -e $home && ! -L $home && ! -L /home && $(stat -c %u /home) == 0 ]] || die account
    [[ -z $(find /home -maxdepth 0 -perm /022 -print) ]] || die account
    work=$(mktemp -d /home/.sesway-XXXXXX)
    trap 'rm -rf -- "$work"' EXIT
    printf '%s\n' "$public" > "$work/key"
    ssh-keygen -lf "$work/key" >/dev/null 2>&1 || die publicKey
    mkdir -m 700 "$work/home" "$work/home/.ssh"
    install -m 600 "$work/key" "$work/home/.ssh/authorized_keys"
    useradd -M -U -d "$home" -s /bin/bash "$account"
    trap 'userdel "$account" || :; rm -rf -- "$work"' EXIT
    chown -R "$account:$account" "$work/home"
    mv -T "$work/home" "$home"
    trap 'rm -rf -- "$work"' EXIT
    printf 'created\n'
    exit
fi
[[ -d /run/systemd/system ]] || die platform
[[ -n $connection && $connection != *$'\n'* ]] || die access
read -r peer source destination port extra <<< "$connection"
[[ -z $extra && $peer =~ ^[0-9a-fA-F:.]+$ && $destination =~ ^[0-9a-fA-F:.]+$ && $source =~ ^[0-9]+$ && $port =~ ^[0-9]+$ ]] || die access
[[ $port -ge 1 && $port -le 65535 && $account == "$SUDO_USER" && $(id -u "$account") != 0 ]] || die access
session_start() {
    local n=$PPID next cmd ticks
    for ((i=0;i<20 && n>1;i++)); do
        cmd=$(cat "/proc/$n/comm") || return 1
        read -r next ticks < <(awk '{print $4,$22}' "/proc/$n/stat")
        if [[ $cmd == sshd || $cmd == sshd-session ]]; then printf '%s' "$ticks"; return; fi
        n=$next
    done
    return 1
}
if [[ $action == accept || $action == revert ]]; then
    [[ -f $base/active && $(cat "$base/owner") == "$account" ]] || die noTrial
    if [[ $action == accept ]]; then
        [[ $(cat "$base/connection") != "$connection" ]] || die newSession
        started=$(session_start) || die newSession
        [[ $started -gt $(cat "$base/since") ]] || die newSession
        [[ $(date +%s) -lt $(cat "$base/deadline") ]] || die noTrial
        bash "$base/rollback" commit
        printf 'accepted\n'
    else
        bash "$base/rollback" undo
        printf 'reverted\n'
    fi
    exit
fi
[[ $action == ssh || $action == ufw ]] || die platform
session_start >/dev/null || die access
for path in "$base" "$timer" "$unit" "$legacy_base"; do [[ ! -e $path && ! -L $path ]] || die pending; done
if [[ $action == ssh ]]; then
    systemctl is-active --quiet ssh.service || die platform
    [[ -d /etc/ssh/sshd_config.d && ! -e $drop && ! -L $drop && ! -e $legacy_drop && ! -L $legacy_drop ]] || die dropin
    sshd -t || die dropin
    if grep -Eiq '^[[:space:]]*(Match|AuthenticationMethods)[[:space:]]' /etc/ssh/sshd_config /etc/ssh/sshd_config.d/*.conf 2>/dev/null; then die dropin; fi
    [[ $(sshd -T | awk '$1=="authenticationmethods" {print $2}') == any ]] || die dropin
else
    [[ $web == closed || $web == web ]] || die platform
    ! systemctl is-active --quiet firewalld.service || die firewall
    ! systemctl is-active --quiet nftables.service || die firewall
    [[ $(ufw status) == 'Status: inactive' ]] || die firewall
    [[ -f /etc/ufw/user.rules && -f /etc/ufw/user6.rules && -f /etc/default/ufw ]] || die firewall
    rules=$(ufw show added) || die firewall
    if grep -q '^ufw ' <<< "$rules"; then die firewall; fi
    if [[ $peer == *:* ]]; then grep -q '^IPV6=yes' /etc/default/ufw || die firewall; fi
fi
mkdir -m 700 "$base"
trap 'rm -rf "$base"' EXIT
printf '%s\n' "$connection" > "$base/connection"
printf '%s\n' "$account" > "$base/owner"
printf '%s\n' "$action" > "$base/action"
date -d '+5 minutes' +%s > "$base/deadline"
if [[ $action == ufw ]]; then
    cp -a /etc/ufw "$base/ufw"
    cp -a /etc/default/ufw "$base/default"
fi
cat > "$base/rollback" <<'RESTORE'
#!/bin/bash
set -eu
export PATH=/usr/sbin:/usr/bin:/sbin:/bin
base=/var/lib/sesway-guard
if [[ $1 == timer ]]; then
    exec 9>/run/sesway-linux.lock
    flock 9
fi
[[ -f $base/active ]] || exit 0
if [[ $1 != commit && -f $base/changed ]]; then
    if [[ $(cat "$base/action") == ssh ]]; then
        rm -f /etc/ssh/sshd_config.d/00-sesway.conf
        sshd -t && systemctl reload ssh.service || exit 1
    else
        ufw --force disable
        cp -a "$base/ufw/." /etc/ufw/
        cp -a "$base/default" /etc/default/ufw
    fi
fi
if [[ -f $base/armed ]]; then systemctl disable --now sesway-guard.timer; fi
rm -f /etc/systemd/system/sesway-guard.{timer,service}
systemctl daemon-reload
rm -rf "$base"
RESTORE
touch "$base/active"
trap 'bash "$base/rollback" undo' EXIT
cat > "$unit" <<'UNIT'
[Unit]
Description=Revert a pending Sesway policy
[Service]
Type=oneshot
ExecStart=/bin/bash /var/lib/sesway-guard/rollback timer
Restart=on-failure
RestartSec=30
UNIT
cat > "$timer" <<'TIMER'
[Unit]
Description=Sesway five minute verification window
[Timer]
OnActiveSec=300s
AccuracySec=1s
[Install]
WantedBy=timers.target
TIMER
chmod 644 "$unit" "$timer"
systemctl daemon-reload
touch "$base/armed"
systemctl enable --now sesway-guard.timer
systemctl is-active --quiet sesway-guard.timer
touch "$base/changed"
if [[ $action == ssh ]]; then
    cat > "$drop" <<'POLICY'
PermitRootLogin no
PasswordAuthentication no
KbdInteractiveAuthentication no
PermitEmptyPasswords no
PubkeyAuthentication yes
X11Forwarding no
StrictModes yes
MaxAuthTries 4
POLICY
    sshd -t
    for who in "$account" root; do
        effective=$(sshd -T -C "user=$who,host=$peer,addr=$peer,laddr=$destination,lport=$port")
        while read -r option setting; do
            grep -Fxiq "$option $setting" <<< "$effective" || die dropin
        done < "$drop"
    done
    systemctl reload ssh.service
else
    ufw allow from "$peer" to any port "$port" proto tcp
    if [[ $web == web ]]; then ufw allow 80/tcp; ufw allow 443/tcp; fi
    ufw default deny incoming
    ufw default allow outgoing
    ufw --force enable
    ufw status | grep -q '^Status: active' || die firewall
fi
awk -v hz="$(getconf CLK_TCK)" '{printf "%.0f\n", $1*hz}' /proc/uptime > "$base/since"
trap - EXIT
printf 'trial\n'
}
main "$@" </dev/null
