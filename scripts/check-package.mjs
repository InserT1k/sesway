// Compare the Windows publish tree and the actual MSI installation.
import { createHash } from 'node:crypto';
import { createReadStream, readFileSync, writeFileSync, readdirSync, mkdirSync } from 'node:fs';
import { join } from 'node:path';

if (process.env.GITHUB_ACTIONS) process.on('uncaughtExceptionMonitor',error => {
  console.error('::error::'+String(error.message).replace(/[\r\n]/g,' ').slice(0,260));
});
const [root,mode] = process.argv.slice(2);
const report = 'artifacts/audit';
const manifest = join(report,'files.json');
const allowed = new Set(readFileSync(new URL('./payload.txt',import.meta.url),'utf8').trim().split(/\r?\n/).map(x => x.toLowerCase()));
const files = [];
async function scan(folder) {
  for (const item of readdirSync(join(root,folder),{withFileTypes:true})) {
    const path = folder+item.name;
    if (item.isDirectory() && !item.isSymbolicLink()) { await scan(path+'/'); continue; }
    if (!item.isFile() || item.isSymbolicLink()) throw Error('Unexpected file type in payload');
    const sha = createHash('sha256');
    let bytes = 0;
    for await (const chunk of createReadStream(join(root,path))) { bytes += chunk.length; sha.update(chunk); }
    files.push({path,bytes,sha256:sha.digest('hex')});
  }
}
await scan('');
files.sort((a,b) => a.path < b.path ? -1 : a.path > b.path ? 1 : 0);
const browser = files.filter(item => item.path.startsWith('WebView2Runtime/'));
const app = files.filter(item => !item.path.startsWith('WebView2Runtime/') && item.path !== 'webview2-runtime.json');
if (mode === 'installed') {
  const published = JSON.parse(readFileSync(manifest,'utf8'));
  if (JSON.stringify(files) !== JSON.stringify(published)) throw Error('MSI installation differs from audited payload');
} else {
  for (const {path} of app) {
    if (!allowed.delete(path.toLowerCase())) throw Error('Unexpected application payload file: '+path);
  }
  if (allowed.size) throw Error('Missing required files: '+[...allowed].join(', '));
  if (mode === 'base') {
    if (files.length !== app.length) throw Error('Expected clean base publish directory');
    console.log('Validated '+files.length+' application files');
    process.exit(0);
  }
  if (!browser.length || !files.some(f => f.path === 'webview2-runtime.json')) throw Error('Missing browser payload');
  const original = JSON.parse(readFileSync('artifacts/browser-files.json','utf8').replace(/^\uFEFF/,''));
  if (browser.length !== original.length || browser.some(f => original.find(b => b.path === f.path)?.sha256 !== f.sha256))
    throw Error('Bundled WebView2 differs from the verified Microsoft archive');
  mkdirSync(report,{recursive:true});
  writeFileSync(manifest,JSON.stringify(files,null,2)+'\n');
}
const mib = list => (list.reduce((sum,f) => sum+f.bytes,0)/1048576).toFixed(1);
const summary = 'HostDesk '+mib(app)+' MiB, WebView2 '+mib(browser)+' MiB, total '+mib(files)+' MiB ('+files.length+' files)';
console.log(summary);
if (process.env.GITHUB_STEP_SUMMARY)
  writeFileSync(process.env.GITHUB_STEP_SUMMARY,(mode === 'installed' ? 'Verified installed files. ' : 'Audited package. ')+summary+'\n\n',{flag:'a'});
