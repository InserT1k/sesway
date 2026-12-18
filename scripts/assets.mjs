import { copyFileSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';

const target = 'src/HostDesk.App/web/vendor';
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

// Ship a single offline script with exactly the modes supported in the editor.
const cm = 'node_modules/codemirror';
const modes = ['shell','javascript','yaml','python','xml','css','htmlmixed','sql','properties',
  'toml','nginx','dockerfile','powershell','clike','go','rust','markdown','diff','ruby','perl'];
const parts = ['lib/codemirror','addon/mode/simple','addon/runmode/runmode','addon/search/searchcursor',
  'addon/edit/matchbrackets','addon/edit/closebrackets','addon/comment/comment', ...modes.map(m => 'mode/'+m+'/'+m)];
writeFileSync(target+'/editor-lib.js',parts.map(p => readFileSync(cm+'/'+p+'.js','utf8')).join('\n;\n'));
copyFileSync(cm+'/lib/codemirror.css',target+'/codemirror.css');
copyFileSync(cm+'/LICENSE',target+'/codemirror-LICENSE.txt');
