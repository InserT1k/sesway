#!/bin/bash
# Loopback RDP servers inside WSL for tests/windows/LinuxServers. Runs as root, stays in the foreground.
set -e
id tester >/dev/null 2>&1 || useradd -m -s /bin/bash tester
echo 'tester:Test-pass1' | chpasswd
# The xrdp desktop ends on its own after 25 s, like a user who logs out.
printf 'xterm &\nsleep 25\n' > /home/tester/.xsession
chown tester /home/tester/.xsession
sed -i 's/^port=3389/port=3390/; s/^autorun=.*/autorun=Xvnc/' /etc/xrdp/xrdp.ini
mkdir -p /run/xrdp
/usr/sbin/xrdp-sesman
/usr/sbin/xrdp
# FreeRDP's shadow server: NLA only and a self-signed certificate, like GNOME Remote Desktop.
Xvfb :7 -screen 0 1024x768x24 &
sleep 1
DISPLAY=:7 xterm &
echo "tester:::$(winpr-hash3 -u tester -p Test-pass1 -f 1):::" > /tmp/sam
DISPLAY=:7 freerdp-shadow-cli3 /port:3391 /sam-file:/tmp/sam > /tmp/shadow.log 2>&1 &
echo servers started
sleep 1500
