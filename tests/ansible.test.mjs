import test from 'node:test';
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { mkdtempSync, mkdirSync, writeFileSync, readFileSync, statSync, chmodSync } from 'node:fs';
import { join } from 'node:path';
import { tmpdir } from 'node:os';

globalThis.window = { chrome:{ webview:{ addEventListener() {}, postMessage() {} } }, addEventListener() {} };
const { commandLine } = await import('../src/Sesway.App/web/ansible.js');
// The line runs on a Linux or macOS shell (WSL on Windows), so it is executed where bash and coreutils are.
const posix = { skip:process.platform === 'win32' && 'runs on the control node, not on Windows' };

// Runs the typed line in bash with a stand-in "ansible" that prints its arguments.
function run(options,withAnsible = true) {
  const home = mkdtempSync(join(tmpdir(),'sesway-ansible-'));
  const bin = join(home,'bin');
  mkdirSync(bin);
  if (withAnsible) for (const name of ['ansible','ansible-playbook']) {
    writeFileSync(join(bin,name),'#!/bin/sh\nprintf "%s|" "$(basename "$0")" "$@"\n');
    chmodSync(join(bin,name),0o755);
  }
  const line = commandLine({ missing:'no ansible', ...options });
  assert.ok(line.startsWith(' ') && line.endsWith('\r') && !line.slice(0,-1).includes('\n'));
  const output = execFileSync('bash',['-c',line.slice(0,-1)],{ env:{ HOME:home, PATH:bin+':/usr/bin:/bin', TERM:'dumb' } }).toString();
  return { home,output };
}

test('the inventory reaches the control node privately and the playbook runs with it',posix,() => {
  const inventory = '# Sesway\nall:\n  hosts:\n    "Бастіон":\n      ansible_host: "10.0.0.1"\n';
  const { home,output } = run({ inventory,mode:'playbook',target:"/srv/it's/site.yml",check:true,askPass:true,askBecome:false });
  const file = join(home,'.cache/sesway/inventory.yml');
  assert.equal(readFileSync(file,'utf8'),inventory);
  assert.equal(statSync(file).mode & 0o777,0o600);
  assert.match(output,/ansible-playbook\|-i\|.*\/\.cache\/sesway\/inventory\.yml\|\/srv\/it's\/site\.yml\|--check\|--diff\|-k\|$/);
});

test('an ad-hoc command is passed to the shell module as one argument',posix,() => {
  const { output } = run({ inventory:'all: {}\n',mode:'command',target:'df -h / && echo "$HOME" `id`',askBecome:true });
  assert.match(output,/^.*ansible\|all\|-i\|.*inventory\.yml\|-m\|ansible\.builtin\.shell\|-a\|df -h \/ && echo "\$HOME" `id`\|-K\|$/);
});

test('without Ansible the line explains what to install',posix,() => {
  assert.equal(run({ inventory:'all: {}\n',mode:'command',target:'uptime' },false).output.trim(),'no ansible');
});

test('a Windows playbook path is translated inside WSL', () => {
  const line = commandLine({ inventory:'',mode:'playbook',target:'C:\\Ops\\site.yml',wslPath:true,missing:'' });
  assert.ok(line.includes(`"$(wslpath -u 'C:\\Ops\\site.yml')"`));
});
