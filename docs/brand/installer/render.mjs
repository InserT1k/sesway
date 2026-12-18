// Renders art.html into the WixUI bitmaps (dialog 493x312, banner 493x58).
// Needs Playwright with Chromium and ImageMagick; run from the repository root.
import { createRequire } from 'node:module';
import { execFileSync } from 'node:child_process';
import { pathToFileURL } from 'node:url';
import { resolve } from 'node:path';

const { chromium } = createRequire(import.meta.url)('playwright');
const source = 'docs/brand/installer';
const dir = 'src/Sesway.Installer/art';
const browser = await chromium.launch();
const page = await browser.newPage({ deviceScaleFactor: 1, viewport: { width: 600, height: 500 } });
await page.goto(pathToFileURL(resolve(source, 'art.html')).href);
await page.evaluate(() => document.fonts.ready);
for (const id of ['dialog', 'banner']) {
  const png = `${dir}/${id}.png`;
  await page.locator('#' + id).screenshot({ path: png });
  execFileSync('convert', [png, '-type', 'TrueColor', `BMP3:${dir}/${id}.bmp`]);
  execFileSync('rm', [png]);
}
await browser.close();
