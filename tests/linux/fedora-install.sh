#!/usr/bin/env bash
# Runs inside a Fedora container (docker run --privileged, for the WebKitGTK sandbox): installs the
# .rpm given as $1 with dnf, so its dependencies must resolve from Fedora's own repositories, then
# starts Sesway as an ordinary user under Xvfb and checks that the window loads its page.
set -euo pipefail
rpm=$1
dnf -y -q install "$rpm" xorg-x11-server-Xvfb dbus-daemon gnome-keyring procps-ng
test -x /usr/bin/sesway && test -f /opt/sesway/web/index.html && test -f /usr/share/applications/com.sesway.Sesway.desktop
grep -qx 'baseurl=https://sesway.com/rpm' /etc/yum.repos.d/sesway.repo
useradd -m tester
cat > /home/tester/run.sh <<'SH'
export GSK_RENDERER=cairo LIBGL_ALWAYS_SOFTWARE=1 SESWAY_TRACE=1
eval "$(printf test | gnome-keyring-daemon --unlock --components=secrets)"
sesway > ~/installed.log 2>&1 &
sleep 15
kill -0 $! || { cat ~/installed.log; exit 1; }
grep -q 'sesway: navigate' ~/installed.log || { cat ~/installed.log; exit 1; }
kill $!
SH
chown tester /home/tester/run.sh
su tester -c 'xvfb-run -a -s "-screen 0 1400x900x24" dbus-run-session -- bash ~/run.sh'
dnf -y -q remove sesway
echo "Fedora $(rpm -E %fedora): rpm installs and starts"
