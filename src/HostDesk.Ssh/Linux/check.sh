#!/bin/sh
# Configuration evidence only. Never print keys, account names or config files.
export LC_ALL=C PATH=/usr/sbin:/usr/bin:/sbin:/bin
result() { printf '%s\t%s\n' "$1" "$2"; }
expect() {
    if [ -z "$2" ]; then result "$1" unknown
    elif [ "$2" = "$3" ]; then result "$1" pass
    else result "$1" review; fi
}
[ "$(cat /proc/sys/kernel/ostype 2>/dev/null)" = Linux ] || exit 125
config=$(sshd -T 2>/dev/null) || config=
opt() { printf '%s\n' "$config" | awk -v name="$1" '$1==name {print $2; exit}'; }
expect rootLogin "$(opt permitrootlogin)" no
expect passwordLogin "$(opt passwordauthentication)" no
expect emptyPassword "$(opt permitemptypasswords)" no
expect publicKey "$(opt pubkeyauthentication)" yes
expect forwardX "$(opt x11forwarding)" no
expect strictModes "$(opt strictmodes)" yes
tries=$(opt maxauthtries)
case "$tries" in ''|*[!0-9]*) result attempts unknown;; *)
    if [ "$tries" -le 4 ]; then result attempts pass; else result attempts review; fi;;
esac
permissions() {
    meta=$(stat -c '%u:%a' -- "$2" 2>/dev/null) || { result "$1" unknown; return; }
    if [ ! -L "$2" ] && printf '%s\n' "$meta" | grep -Eq "^$3:$4$"; then result "$1" pass
    else result "$1" review; fi
}
permissions passwdMode /etc/passwd 0 '[46][04][04]'
permissions shadowMode /etc/shadow 0 '(0|[46][04]0)'
permissions sshMode /etc/ssh/sshd_config 0 '[46][04][04]'
uid=$(id -u)
permissions keyFolder "$HOME/.ssh" "$uid" '700'
permissions authorized "$HOME/.ssh/authorized_keys" "$uid" '[46]00'
if [ -r /etc/passwd ]; then
    expect rootCount "$(awk -F: '$3==0 {n++} END{print n+0}' /etc/passwd)" 1
else result rootCount unknown; fi
ufw_state=$(ufw status 2>/dev/null | awk 'NR==1 && $1=="Status:" {print $2}')
if [ "$ufw_state" = active ] || firewall-cmd --state >/dev/null 2>&1; then result firewall pass
elif [ "$ufw_state" = inactive ]; then result firewall review
else result firewall unknown; fi
service() {
    if ! systemctl show --property=Version --value 2>/dev/null | grep -q .; then result "$1" unknown; return; fi
    key=$1; shift
    for name in "$@"; do
        if systemctl is-active --quiet "$name" 2>/dev/null; then result "$key" pass; return; fi
    done
    result "$key" review
}
service logging systemd-journald rsyslog syslog-ng
service auditService auditd
service patchTimer apt-daily-upgrade.timer dnf-automatic-install.timer
expect timeSync "$(timedatectl show -p NTPSynchronized --value 2>/dev/null)" yes
expect aslr "$(cat /proc/sys/kernel/randomize_va_space 2>/dev/null)" 2
expect linkPolicy "$(cat /proc/sys/fs/protected_symlinks 2>/dev/null)" 1
expect hardlinkPolicy "$(cat /proc/sys/fs/protected_hardlinks 2>/dev/null)" 1
df -Pk /var/log 2>/dev/null | awk 'NR==2 && $5~/^[0-9]+%$/ {print "logSpace\t" (($5+0)<90?"pass":"review"); ok=1} END {if(!ok) print "logSpace\tunknown"}'
