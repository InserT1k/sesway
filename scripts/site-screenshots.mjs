// Captures the screenshots used by the website in English and Ukrainian as PNG. See site/README.md for turning them into site/img/*.webp.
// Needs the same setup as tests/ui.mjs: npm ci, npm run assets, dotnet build tests/UiHost -c Release.
import { chromium } from 'playwright';
import { spawn } from 'node:child_process';
import { createInterface } from 'node:readline';
import { join, resolve, basename } from 'node:path';
import { mkdtempSync, mkdirSync, writeFileSync, readFileSync, readdirSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { randomBytes } from 'node:crypto';
import { once } from 'node:events';

const out = resolve(process.argv[2] ?? 'artifacts/site-shots');
mkdirSync(out, { recursive: true });
const flat = (o, p = '', r = {}) => { for (const [k, v] of Object.entries(o)) typeof v === 'object' ? flat(v, p + k + '.', r) : r[p + k] = v; return r; };
const uk = flat(JSON.parse(readFileSync('src/Sesway.App/web/uk.json', 'utf8')));
const en = flat(JSON.parse(readFileSync('src/Sesway.App/web/en.json', 'utf8')));
const root = mkdtempSync(join(tmpdir(), 'sesway-site-'));
const remote = join(root, 'server'); mkdirSync(remote);
const server = spawn('node', [resolve('tests/server.cjs')], { cwd: remote, stdio: ['pipe', 'pipe', 'inherit'] });
const [line] = await once(createInterface({ input: server.stdout }), 'line');
const { port, password } = JSON.parse(line);
const browser = await chromium.launch({ executablePath: process.env.CHROMIUM_PATH });

async function run(lang) {
  const T = text => { if (lang === 'uk') return text; const key = Object.keys(uk).find(k => uk[k] === text); return key && en[key] ? en[key] : text; };
  for (const name of readdirSync(remote)) rmSync(join(remote, name), { recursive: true, force: true });
  for (const folder of ['nginx', 'releases', 'backups']) mkdirSync(join(remote, folder), { recursive: true });
  for (const [name, size] of Object.entries({ 'docker-compose.yml': 1240, 'deploy.sh': 830, 'nginx.conf': 2650, 'access.log': 1840000, 'site.tar.gz': 5400000, 'diagram.png': 88000, 'README.md': 3100 }))
    writeFileSync(join(remote, name), randomBytes(size));
  const work = join(root, lang); mkdirSync(work);
  writeFileSync(join(work, 'payload.bin'), randomBytes(70001));
  const host = spawn('dotnet', ['tests/UiHost/bin/Release/net10.0/UiHost.dll', work], { stdio: ['pipe', 'pipe', 'inherit'], env: { ...process.env, SESWAY_TEST_WSL: 'fixture' } });
  const page = await browser.newPage({ viewport: { width: 1280, height: 800 }, deviceScaleFactor: 2 });
  page.setDefaultTimeout(15000);
  createInterface({ input: host.stdout }).on('line', l => page.evaluate(data => window.deliver({ data }), JSON.parse(l)).catch(() => {}));
  await page.exposeFunction('send', v => host.stdin.write(JSON.stringify(v) + '\n'));
  await page.addInitScript(() => { window.chrome ??= {}; window.chrome.webview = { postMessage: v => window.send(v), addEventListener: (_, r) => { window.deliver = r; } }; });
  await page.context().route('**/*', route => {
    const url = new URL(route.request().url());
    if (url.hostname !== 'sesway.invalid') return route.abort();
    return route.fulfill({ path: resolve('src/Sesway.App/web', url.pathname.includes('/vendor/') ? 'vendor' : '', basename(url.pathname)) });
  });
  await page.goto('https://sesway.invalid/index.html');
  await page.locator('body:not([hidden])').waitFor();
  const decline = page.locator('#release').getByRole('button', { name: 'Не перевіряти', exact: true });
  if (await decline.count()) await decline.click();
  if (lang === 'en') {
    await page.keyboard.press('Control+Comma');
    await page.getByRole('combobox', { name: 'Мова' }).selectOption('en');
    await page.locator('dialog[open]').getByText('Settings', { exact: true }).waitFor();
    await page.keyboard.press('Escape');
  }
  const click = text => page.getByRole('button', { name: T(text), exact: true }).first().click();
  const shot = name => page.screenshot({ path: join(out, `${name}-${lang}.png`), animations: 'disabled' });
  await click('Дії з профілями');
  await page.getByRole('menuitem', { name: T('Нова папка'), exact: true }).click();
  await page.getByRole('textbox', { name: T('Назва'), exact: true }).fill('Production');
  await click('Зберегти');
  for (const name of ['web-01', 'db-01']) {
    await click('Новий профіль');
    for (const [label, value] of Object.entries({ 'Назва': name, 'Адреса': '127.0.0.1', 'Користувач': 'fixture', 'Порт': String(port) }))
      await page.getByRole(label === 'Порт' ? 'spinbutton' : 'textbox', { name: T(label), exact: true }).fill(value);
    await click('Зберегти');
    await page.locator('#tree .item').filter({ hasText: name }).dragTo(page.locator('#tree').getByText('Production'));
  }
  await page.mouse.move(0, 0);
  await page.waitForTimeout(300);
  await shot('home');
  await page.locator('#tree .item').filter({ hasText: 'web-01' }).dblclick();
  await page.locator('input[type=password]').fill(password);
  await page.locator('dialog button.primary').click();
  await page.getByText(T('Перевірте ключ сервера'), { exact: true }).waitFor();
  await shot('hostkey');
  await click('Довіряти й зберегти');
  await page.locator('.xterm-rows').getByText('ready', { exact: false }).first().waitFor();
  await page.locator('footer .metric.error').waitFor();
  const tool = label => page.locator('#sessionTools').getByRole('button', { name: T(label), exact: true }).click();
  const dismiss = () => page.locator('dialog[open]').last().locator('.workHeader button').click();
  await tool('Монітор'); await page.getByText(/deploy pts/).waitFor(); await shot('monitor'); await dismiss();
  await tool('Docker'); await page.locator('.serviceRow').getByText('web-01').waitFor();
  await click('CPU і RAM'); await page.locator('.serviceRow').getByText(/64 MiB/).waitFor(); await shot('docker'); await dismiss();
  await tool('Аудит'); await page.locator('dialog[open] .workTools button.primary').first().click(); await page.locator('dialog[open]').getByText(/20/).first().waitFor(); await shot('audit'); await dismiss();
  await page.locator('.xterm-helper-textarea').first().focus();
  await page.keyboard.press('Control+Shift+S');
  await click('Відвантажити');
  await page.locator('.transfers').getByText(T('Передачу завершено'), { exact: true }).first().waitFor();
  await page.locator('#files table').getByText('payload.bin', { exact: true }).waitFor();
  await page.locator('#files tr[data-name="docker-compose.yml"]').click();
  await page.locator('#files tr[data-name="nginx.conf"]').click({ modifiers: ['Control'] });
  await page.waitForTimeout(400);
  await shot('sftp');
  await page.keyboard.press('Control+Shift+L'); await page.waitForSelector('body.light'); await shot('sftp-light');
  await page.close(); host.stdin.end(); await once(host, 'exit');
}
try { for (const lang of ['en', 'uk']) await run(lang); console.log('saved to', out); }
finally { await browser.close(); server.kill(); }
