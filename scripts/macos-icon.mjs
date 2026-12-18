// Renders docs/brand/sesway-macos-icon.svg into packaging/macos/AppIcon.icns.
// Run after changing the icon: node scripts/macos-icon.mjs (needs Playwright's Chromium).
// The .icns container is a list of PNG images tagged by size, written here without Xcode.
import { chromium } from 'playwright';
import { readFile, writeFile, mkdir } from 'node:fs/promises';

const svg = await readFile(new URL('../docs/brand/sesway-macos-icon.svg', import.meta.url), 'utf8');
// Tag and pixel size of each image macOS looks for (1x and 2x of 16, 32, 128, 256, 512).
const entries = [['icp4', 16], ['icp5', 32], ['ic11', 32], ['icp6', 64], ['ic12', 64], ['ic07', 128], ['ic13', 256], ['ic08', 256], ['ic14', 512], ['ic09', 512], ['ic10', 1024]];
const browser = await chromium.launch();
const page = await browser.newPage();
const rendered = new Map();
for (const size of new Set(entries.map(([, size]) => size))) {
  await page.setViewportSize({ width: size, height: size });
  await page.setContent(`<style>html,body{margin:0;background:transparent}svg{display:block;width:${size}px;height:${size}px}</style>${svg}`);
  rendered.set(size, await page.screenshot({ omitBackground: true, type: 'png' }));
}
await browser.close();
const chunks = entries.map(([tag, size]) => {
  const png = rendered.get(size);
  const header = Buffer.alloc(8);
  header.write(tag, 0, 'ascii');
  header.writeUInt32BE(png.length + 8, 4);
  return Buffer.concat([header, png]);
});
const body = Buffer.concat(chunks);
const head = Buffer.alloc(8);
head.write('icns', 0, 'ascii');
head.writeUInt32BE(body.length + 8, 4);
await mkdir(new URL('../packaging/macos/', import.meta.url), { recursive: true });
await writeFile(new URL('../packaging/macos/AppIcon.icns', import.meta.url), Buffer.concat([head, body]));
console.log('packaging/macos/AppIcon.icns', body.length + 8, 'bytes');
