import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, readdirSync } from 'node:fs';

const web = 'src/HostDesk.App/web/';
const read = name => JSON.parse(readFileSync(web + name + '.json'));
const palettes = read('tokens');
const { light, dark, ...common } = read('pairs');
function luminance(hex) {
  const components = hex.slice(1).match(/../g).map(pair => parseInt(pair,16)/255);
  const [r,g,b] = components.map(c => c <= 0.04045 ? c/12.92 : ((c+0.055)/1.055)**2.4);
  return 0.2126*r + 0.7152*g + 0.0722*b;
}
for (const [theme,palette] of Object.entries(palettes)) {
  test(theme + ' WCAG AA', () => {
    const failures = [];
    function compare(text, bg, min) {
      const a = luminance(text), b = luminance(palette[bg]);
      const ratio = (Math.max(a,b)+0.05)/(Math.min(a,b)+0.05);
      if (ratio < min) failures.push([text,bg,ratio.toFixed(2)]);
    }
    for (const source of [common,theme === 'dark' ? dark : light])
      for (const [name,backgrounds] of Object.entries(source))
        for (const bg of backgrounds) compare(palette[name],bg,name === 'border.strong' ? 3 : 4.5);
    assert.equal(palette.ansi.length,16);
    palette.ansi.forEach((color,i) => compare(color,'surface.1',i === 0 ? 1 : 4.5));
    assert.deepEqual(failures,[]);
  });
}
test('no hardcoded colors in application source', () => {
  for (const file of readdirSync('src',{recursive:true})) {
    if (/(^|[\\/])(vendor|bin|obj)[\\/]/.test(file) || !/\.(cs|xaml|css|js|html|json)$/.test(file)
        || file.endsWith('tokens.json')) continue;
    const source = readFileSync('src/' + file,'utf8');
    assert.doesNotMatch(source, /#[\da-f]{3,8}\b|\brgba?\s*\(/i, file);
  }
});
test('matching interface resources', () => {
  assert.deepEqual(Object.keys(read('uk')).sort(),Object.keys(read('en')).sort());
});
