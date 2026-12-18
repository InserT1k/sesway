"""Unprivileged policy integration test. No system services or accounts are used."""
from pathlib import Path
import os
import subprocess
import tempfile

assert os.geteuid() != 0, 'Run as a normal user'
script = Path('src/HostDesk.Ssh/Linux/harden.sh').read_text()
check = Path('src/HostDesk.Ssh/Linux/check.sh').read_text()
evidence = subprocess.check_output(['/bin/sh','-s'],input=check,text=True).splitlines()
assert len(evidence) == 22 and len(set(line.split('\t')[0] for line in evidence)) == 22
assert all(line.split('\t')[1] in ('unknown','review','pass') for line in evidence)

with tempfile.TemporaryDirectory() as folder:
    root = Path(folder)
    base = root/'var/lib/hostdesk-guard'
    drop = root/'etc/ssh/sshd_config.d/00-hostdesk.conf'
    for directory in ('etc/systemd/system','etc/default','etc/ufw','run/systemd/system','home','var/lib', 'mock', 'etc/ssh/sshd_config.d'):
        (root/directory).mkdir(parents=True)
    for name in ('etc/debian_version','etc/ufw/user.rules','etc/ufw/user6.rules','etc/default/ufw'):
        (root/name).write_text('original')
    for name in ('/etc/','/var/lib/','/run/','/home'):
        script = script.replace(name,str(root)+name)
    script = script.replace('$work'+str(root)+'/home','$work/home')
    script = script.replace('$EUID == 0','$EUID != 0').replace(') == 0 ]] || die account',') == "$EUID" ]] || die account')
    script = script.replace('PATH=/usr/sbin:/usr/bin:/sbin:/bin','PATH='+folder+'/mock')
    for exe in ('bash','rm','awk','date','stat','getconf','flock','find','mkdir','chmod','cat','cp','touch','grep','mktemp','mv','install','ssh-keygen'):
        (root/'mock'/exe).symlink_to('/usr/bin/'+exe)
    mocks = {
        'systemctl': '''case "$*" in
            *nftables*|*firewalld*) exit 3;;
            "enable --now"*) test "$FAIL" != timer;;
            "reload ssh.service") test "$FAIL" != reload || test ! -e "$ROOT/etc/ssh/sshd_config.d/00-hostdesk.conf";;
            esac''',
        'sshd': '''if [[ $1 == -T ]]; then
             if [[ $# == 1 ]]; then echo "authenticationmethods any"
             else cat "$ROOT/etc/ssh/sshd_config.d/00-hostdesk.conf"; fi
             fi''',
        'ufw': '''case "$*" in
            status) echo "Status: $(cat "$ROOT/status")";;
            "--force enable") echo active > "$ROOT/status";;
            "--force disable") echo inactive > "$ROOT/status";;
            "default deny incoming") echo modified > "$ROOT/etc/default/ufw";;
            esac''',
        'getent':'exit 2','useradd':'exit 0','userdel':'exit 0','id':'echo 1001','chown':'exit 0'
    }
    for name,body in mocks.items():
        file = root/'mock'/name
        file.write_text('#!/bin/bash\n'+body+'\n')
        file.chmod(0o700)
    script = script.replace('if [[ $action == accept ||','session_start() { echo "$STARTED"; }\nif [[ $action == accept ||')
    def run(action,port=1234,fail='',expected=True,started='999999999999',key=''):
        response = subprocess.run(['/bin/bash','-s','--',action,'admin',f'192.0.2.1 {port} 192.0.2.2 2222',key,'closed'],
            text=True,input=script,env=dict(ROOT=folder,SUDO_USER='admin',STARTED=started,FAIL=fail),capture_output=True,timeout=8)
        assert (response.returncode == 0) == expected, (action,response.stderr,response.stdout)
        return response.stderr
    subprocess.check_call(['ssh-keygen','-q','-N','','-t','ed25519','-f',str(root/'test')])
    public = ' '.join((root/'test.pub').read_text().split()[:2])
    run('create',key=public)
    auth = root/'home/admin/.ssh/authorized_keys'
    assert auth.read_text().strip() == public
    assert auth.stat().st_mode & 0o777 == 0o600 and auth.parent.stat().st_mode & 0o777 == 0o700
    run('create',key=public,expected=False)
    for failure in ('timer','reload'):
        run('ssh',fail=failure,expected=False)
        assert not base.exists() and not drop.exists()
    run('ssh')
    assert 'PasswordAuthentication no' in drop.read_text()
    assert 'pending' in run('ufw',expected=False)
    assert 'newSession' in run('accept',expected=False)
    assert 'newSession' in run('accept',4321,expected=False,started='1')
    run('revert')
    assert not base.exists() and not drop.exists()
    (root/'status').write_text('inactive')
    run('ufw')
    assert (root/'status').read_text().strip() == 'active'
    subprocess.check_call(['/bin/bash',base/'rollback','timer'],env=dict(ROOT=folder),timeout=8)
    assert (root/'status').read_text().strip() == 'inactive' and not base.exists()
    assert (root/'etc/default/ufw').read_text() == 'original'
    run('ssh')
    run('accept',4321)
    assert not base.exists() and drop.exists()
print('PASS · read-only Linux checks, mock account, refusal, failure, timer, revert and commit')
