#!/bin/bash
# Loopback RDP servers inside WSL for the Windows ActiveX experiment.
set -x
id tester || useradd -m -s /bin/bash tester
echo 'tester:Test-pass1' | chpasswd
printf 'xinput test-xi2 --root > /tmp/xi.log 2>&1 &\nxterm\n' > /home/tester/.xsession; chown tester /home/tester/.xsession
sed -i 's/^port=3389/port=3390/; s/^autorun=.*/autorun=Xvnc/' /etc/xrdp/xrdp.ini
mkdir -p /run/xrdp /var/run/xrdp
/usr/sbin/xrdp-sesman; /usr/sbin/xrdp
Xvfb :7 -screen 0 1024x768x24 & sleep 1
DISPLAY=:7 xterm -geometry 100x30+10+10 &
echo "tester:::$(winpr-hash3 -u tester -p Test-pass1 -f 1):::" > /tmp/sam
DISPLAY=:7 freerdp-shadow-cli3 /port:3391 /sam-file:/tmp/sam > /tmp/shadow.log 2>&1 &
sleep 2
ss -ltn || netstat -ltn
sleep 1200
