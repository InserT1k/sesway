import { build } from 'esbuild';
import { copyFileSync, rmSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';

const target = 'src/Sesway.App/web/vendor';
mkdirSync(target, { recursive: true });
const files = {
  '@xterm/xterm': ['lib/xterm.js', 'css/xterm.css'],
  '@xterm/addon-fit': ['lib/addon-fit.js'],
  '@xterm/addon-search': ['lib/addon-search.js'],
  'js-yaml': ['dist/js-yaml.min.js'],
  'lucide': ['dist/umd/lucide.min.js'],
  '@fontsource/cascadia-mono': ['latin', 'cyrillic'].map(part => `files/cascadia-mono-${part}-400-normal.woff2`)
};
for (const [pkg, sources] of Object.entries(files)) {
  for (const source of sources)
    copyFileSync(`node_modules/${pkg}/${source}`, `${target}/${source.split('/').pop()}`);
  copyFileSync(`node_modules/${pkg}/LICENSE`, `${target}/${pkg.split('/').pop()}-LICENSE.txt`);
}

const {metafile} = await build({
  entryPoints:['scripts/editor-lib.mjs'], outfile:target+'/editor-lib.js',
  platform:'browser',format:'iife',globalName:'SeswayEditor',target:'es2022',
  minify:true,bundle:true,metafile:true,legalComments:'inline'
});
// Keep the license for every dependency actually present in the bundle.
const packages = new Set();
for (const input of Object.keys(metafile.inputs)) {
  const pkg = input.match(/^node_modules\/((?:@[^/]+\/)?[^/]+)\//);
  if (pkg) packages.add(pkg[1]);
}
const licenses = [...packages].sort().map(name => {
  const base = 'node_modules/'+name+'/';
  const {version} = JSON.parse(readFileSync(base+'package.json','utf8'));
  return name+' '+version+'\n'+readFileSync(base+'LICENSE','utf8').trim();
});
writeFileSync(target+'/codemirror-LICENSE.txt',licenses.join('\n\n')+'\n');
// noVNC for the VNC tab. It uses top-level await, so it ships as an ES module.
await build({
  entryPoints:['scripts/vnc-lib.mjs'], outfile:target+'/novnc.js',
  platform:'browser',format:'esm',target:'es2022',minify:true,bundle:true,legalComments:'inline'
});
{
  const base = 'node_modules/@novnc/novnc/';
  const {version} = JSON.parse(readFileSync(base+'package.json','utf8'));
  const parts = ['@novnc/novnc '+version+' (core/, MPL-2.0; source: https://github.com/novnc/noVNC/tree/v'+version+')',
    readFileSync(base+'LICENSE.txt','utf8').trim(), readFileSync(base+'docs/LICENSE.MPL-2.0','utf8').trim(),
    'pako (vendor/pako, MIT)', readFileSync(base+'vendor/pako/LICENSE','utf8').trim()];
  writeFileSync(target+'/novnc-LICENSE.txt',parts.join('\n\n')+'\n');
}
// Remove the obsolete v5 stylesheet on an incremental build.
rmSync(target+'/codemirror.css',{force:true});
