#!/usr/bin/env bash
# Runs inside a Debian or Ubuntu container (docker run --privileged, for the WebKitGTK sandbox):
# installs the .deb given as $1 with apt, so its dependencies must resolve from the distribution's
# own repositories, then starts Sesway as an ordinary user under Xvfb and checks that the window
# loads its page. CI runs it on the newest Ubuntu and Debian testing, where fixed library versions
# (such as libicu74) disappear first.
set -euo pipefail
deb=$1
export DEBIAN_FRONTEND=noninteractive
apt-get update -q
apt-get install -y -q --no-install-recommends "./$deb" xvfb xauth dbus-daemon dbus-x11 gnome-keyring procps
test -x /usr/bin/sesway && test -f /opt/sesway/web/index.html && test -f /usr/share/applications/com.sesway.Sesway.desktop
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
apt-get remove -y -q sesway
. /etc/os-release
echo "$PRETTY_NAME: deb installs and starts"
