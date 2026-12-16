import { copyFileSync, mkdirSync } from 'node:fs';

const target = 'src/HostDesk.App/web/vendor';
mkdirSync(target, { recursive: true });
const files = {
  '@xterm/xterm': ['lib/xterm.js', 'css/xterm.css'],
  '@xterm/addon-fit': ['lib/addon-fit.js'],
  '@xterm/addon-search': ['lib/addon-search.js'],
  'lucide': ['dist/umd/lucide.min.js'],
  '@fontsource/cascadia-mono': ['latin', 'cyrillic'].map(part => `files/cascadia-mono-${part}-400-normal.woff2`)
};
for (const [pkg, sources] of Object.entries(files)) {
  for (const source of sources)
    copyFileSync(`node_modules/${pkg}/${source}`, `${target}/${source.split('/').pop()}`);
  copyFileSync(`node_modules/${pkg}/LICENSE`, `${target}/${pkg.split('/').pop()}-LICENSE.txt`);
}
