// Loopback only. Ephemeral credentials travel through the parent's private pipe.
const { Server, utils } = require('ssh2');
const { randomUUID } = require('node:crypto');
const { spawn } = require('node:child_process');
const { existsSync } = require('node:fs');
const { join } = require('node:path');
const serverPath = process.platform === 'win32'
  ? join(process.env.SystemRoot, 'System32/OpenSSH/sftp-server.exe')
  : '/usr/lib/openssh/sftp-server';
if (!existsSync(serverPath)) throw Error('OpenSSH sftp-server required');
const password = randomUUID();
const user = utils.generateKeyPairSync('ed25519');
const key = utils.parseKey(user.public);
const server = new Server({ hostKeys: [utils.generateKeyPairSync('ed25519').private] }, client => {
  client.on('error', () => {});
  client.on('request',(accept,reject,kind,info) => {
    if (kind === 'cancel-tcpip-forward') return accept();
    if (kind !== 'tcpip-forward' || info.bindAddr !== '127.0.0.1') return reject?.();
    accept();
    setTimeout(() => client.forwardOut(info.bindAddr,info.bindPort,'127.0.0.1',30000,(err,channel) => {
      if (err) return;
      channel.on('error',() => {});
      channel.end('fixture');
    }),50);
  });
  client.on('tcpip',(accept,reject,info) => {
    // The SSH server itself and, for the VNC test, the loopback VNC server are reachable through it.
    if (info.destIP === '127.0.0.1' && (info.destPort === server.address().port || info.destPort === Number(process.env.SESWAY_VNC_PORT))) {
      const stream = accept();
      const relay = require('node:net').connect(info.destPort,'127.0.0.1');
      stream.on('error',() => relay.destroy()); relay.on('error',() => stream.destroy());
      stream.pipe(relay).pipe(stream);
      return;
    }
    if (info.destIP !== '127.0.0.1' || info.destPort !== 5432) return reject();
    const stream = accept();
    stream.on('error',() => {});
    stream.on('data',data => stream.write(data));
  });
  client.on('authentication', auth => {
    if (auth.username === 'fixture') {
      if (auth.method === 'password' && auth.password === password) return auth.accept();
      if (auth.method === 'publickey' && key.getPublicSSH().equals(auth.key.data) &&
          (!auth.signature || key.verify(auth.blob, auth.signature) === true)) return auth.accept();
    }
    auth.reject(['publickey', 'password']);
  });
  client.on('ready', () => client.on('session', acceptSession => {
    const session = acceptSession();
    session.on('exec',require('./operations.cjs'));
    let shell;
    session.on('pty', accept => accept());
    session.on('window-change', (accept, reject, size) => {
      accept?.();
      shell?.write(`size=${size.cols}x${size.rows}\r\n`);
    });
    session.on('shell', accept => {
      shell = accept();
      shell.on('error', () => {});
      shell.write('ready\r\n');
      shell.on('data', data => {
        if (data.toString().includes('disconnect')) client.end();
        else shell.write(data);
      });
    });
    session.on('subsystem', (accept, reject, info) => {
      if (info.name !== 'sftp') return reject();
      const channel = accept();
      const child = spawn(serverPath, [], { stdio: ['pipe', 'pipe', 'ignore'] });
      channel.pipe(child.stdin);
      child.stdout.pipe(channel);
      channel.on('close', () => child.kill());
      channel.on('error', () => child.kill());
      child.stdin.on('error', () => {});
    });
  }));
});
server.listen(0, '127.0.0.1', () => {
  console.log(JSON.stringify({ port: server.address().port, password, key: user.private }));
});
process.stdin.resume();
process.stdin.on('end', () => process.exit());
