import { chromium } from 'playwright';
import { spawn } from 'node:child_process';
import { createInterface } from 'node:readline';
import { join, resolve, basename } from 'node:path';
import { mkdtempSync, mkdirSync, writeFileSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { randomBytes } from 'node:crypto';
import { once } from 'node:events';
import assert from 'node:assert/strict';

const root = mkdtempSync(join(tmpdir(),'hostdesk-'));
const work = join(root,'private');
const remote = join(root,'server');
mkdirSync(work);
mkdirSync(remote);
const sample = randomBytes(70001);
writeFileSync(join(work,'payload.bin'), sample);
const server = spawn('node',[resolve('tests/server.cjs')],{ cwd:remote,stdio:['pipe','pipe','inherit'] });
const browser = await chromium.launch({ executablePath:process.env.CHROMIUM_PATH, args:['--disable-dev-shm-usage'] });
const errors = [];
let host;
async function launch() {
  host = spawn('dotnet',['tests/UiHost/bin/Release/net10.0/UiHost.dll',work],{ stdio:['pipe','pipe','inherit'] });
  const page = await browser.newPage({ viewport:{ width:1280,height:800 } });
  page.setDefaultTimeout(15000);
  page.on('pageerror', error => { errors.push(error.message); console.error(error.message); });
  page.on('console', msg => { if (msg.type() === 'error') console.error(msg.text().slice(0,200)); });
  const messages = createInterface({ input:host.stdout });
  messages.on('line', line => page.evaluate(data => window.deliver({ data }), JSON.parse(line)).catch(() => {}));
  await page.exposeFunction('send', value => host.stdin.write(JSON.stringify(value)+'\n'));
  await page.addInitScript(() => {
    window.chrome ??= {};
    window.chrome.webview = {
      postMessage: value => window.send(value),
      addEventListener: (_, receiver) => { window.deliver = receiver; }
    };
  });
  await page.route('**/*', route => {
    const url = new URL(route.request().url());
    if (url.hostname !== 'hostdesk.invalid') return route.abort();
    const file = basename(url.pathname);
    return route.fulfill({ path:resolve('src/HostDesk.App/web',url.pathname.includes('/vendor/') ? 'vendor' : '', file) });
  });
  await page.goto('https://hostdesk.invalid/index.html');
  await page.locator('body:not([hidden])').waitFor();
  return page;
}
try {
  const [line] = await once(createInterface({ input:server.stdout }), 'line');
  const { port, password, key } = JSON.parse(line);
  let page = await launch();
  const click = text => page.getByRole('button',{ name:text,exact:true }).first().click();
  const wait = text => page.getByText(text,{ exact:true }).first().waitFor();
  async function capture(name) {
    if (process.env.CAPTURE_DIR) await page.screenshot({ path:join(process.env.CAPTURE_DIR,name+'.png') });
  }
  const menu = text => page.getByRole('menuitem',{ name:text,exact:true }).click();
  const tree = page.locator('#tree');
  const nameField = () => page.getByPlaceholder('Назва',{ exact:true });
  await capture('home');
  await click('Нова папка');
  await nameField().fill('Operations');
  await click('Зберегти');
  await tree.getByText('Operations').click({ button:'right' });
  await menu('Перейменувати');
  await nameField().fill('Production');
  await click('Зберегти');
  await tree.getByText('Production').waitFor();
  await click('Новий профіль');
  await capture('editor');
  for (const [name,value] of Object.entries({ Назва:'web-01', Адреса:'127.0.0.1', Користувач:'fixture', Порт:String(port) }))
    await page.getByPlaceholder(name,{ exact:true }).fill(value);
  await click('Зберегти');
  await tree.locator('.item').dragTo(tree.getByText('Production'));
  await tree.locator('details').filter({hasText:'Production'}).getByText('web-01').waitFor();
  await tree.locator('.item').press('F2');
  await nameField().fill('web-primary');
  await click('Зберегти');
  await tree.getByText('web-primary').click({button:'right'});
  await capture('context');
  await menu('Налаштування профілю');
  await nameField().fill('web-01');
  await click('Зберегти');
  await page.locator('#tree .item').dblclick();
  await page.locator('input[type=password]').fill(password);
  await page.locator('dialog button.primary').click();
  await wait('Перевірте ключ сервера');
  assert.equal(await page.evaluate(() => document.activeElement.innerText), 'Скасувати');
  await click('Довіряти й зберегти');
  await wait('Активна');
  await page.locator('.xterm-rows').getByText('ready',{ exact:false }).first().waitFor();
  await page.keyboard.type('hello');
  await page.waitForFunction(() => document.querySelector('.xterm-rows').textContent.includes('hello'));
  await page.keyboard.press('Control+Shift+V');
  await wait('Вставити текст із керуючими символами?');
  await click('Скасувати');
  await page.keyboard.press('Control+Shift+P');
  await page.getByPlaceholder('Команда або профіль').fill('Записати вивід сесії');
  await page.keyboard.press('Enter');
  await page.locator('dialog .primary').click();
  await page.locator('.tab').getByText('Іде запис',{ exact:true }).waitFor();
  await page.locator('.xterm-helper-textarea').first().focus();
  await page.keyboard.type('capture-check');
  await page.waitForFunction(() => document.querySelector('.xterm-rows').textContent.includes('capture-check'));
  await page.locator('.tab').getByRole('button',{name:'Зупинити запис',exact:true}).click();
  await page.locator('.tab').getByText('Іде запис',{ exact:true }).waitFor({ state:'detached' });
  assert.ok(readFileSync(join(work,'received.bin'),'utf8').includes('capture-check'));
  await page.locator('.xterm-helper-textarea').first().focus();
  await page.keyboard.press('Control+Shift+S');
  await click('Відвантажити');
  await page.getByText('payload.bin',{ exact:true }).click();
  await page.locator('.transfers').getByText('Передачу завершено',{ exact:true }).nth(1).waitFor();
  await page.getByRole('button',{name:'Створити каталог',exact:true}).click();
  await page.getByPlaceholder('Створити каталог').fill('folder');
  await page.locator('dialog .primary').click();
  await page.locator('#files').getByText('folder',{exact:true}).waitFor();
  assert.ok(readFileSync(join(work,'received.bin')).equals(sample));
  for (const width of [1280,768,390]) {
    await page.setViewportSize({ width, height:width === 390 ? 480 : 800 });
    for (let n = 0; n < 2; n++) {
      await page.keyboard.press('Control+Shift+L');
      await page.waitForSelector(n === 0 ? 'body.light' : 'body.dark');
      if (process.env.CAPTURE_DIR && width === 1280) {
        await page.screenshot({ path:join(process.env.CAPTURE_DIR,n === 0 ? 'light.png' : 'dark.png') });
      }
      assert.equal(await page.evaluate(() => document.documentElement.scrollWidth),width);
      assert.ok(await page.evaluate(() => document.querySelector('header').scrollWidth <= innerWidth));
    }
  }
  await page.setViewportSize({ width:1280,height:800 });
  await page.keyboard.press('Control+Shift+P');
  await page.getByPlaceholder('Команда або профіль').fill('web-01');
  await page.keyboard.press('Enter');
  await page.locator('input[type=password]').fill(password);
  await page.locator('dialog button.primary').click();
  await page.locator('.tab.active').getByText('Активна').waitFor();
  await page.keyboard.press('Control+Shift+D');
  await page.locator('.vertical .pane:visible').nth(1).waitFor();
  await page.keyboard.press('Control+Shift+E');
  await page.locator('.horizontal .pane:visible').nth(1).waitFor();
  await page.keyboard.press('Control+Shift+P');
  await page.getByPlaceholder('Команда або профіль').fill('Клавіші');
  await page.keyboard.press('Enter');
  await page.getByLabel('Перемкнути тему',{ exact:true }).last().press('Control+Shift+Y');
  await page.locator('dialog .primary').click();
  await page.locator('dialog[open]').waitFor({ state:'detached' });
  await page.keyboard.press('Control+Shift+Y');
  await page.waitForSelector('body.light');
  await page.close();
  host.stdin.end();
  await once(host,'exit');
  page = await launch();
  await page.locator('#tree').getByText('web-01').waitFor();
  await page.waitForSelector('body.light');
  await page.keyboard.press('Control+Shift+Y');
  await page.waitForSelector('body.dark');
  await page.locator('.tab').nth(1).waitFor();
  assert.equal(await page.locator('.tab').getByText('Готова до підключення',{ exact:true }).count(),2);
  assert.equal(await page.locator('input[type=password]').count(),0);
  assert.equal(await page.locator('#panes.horizontal .pane:visible').count(),2);
  assert.ok(!readFileSync(join(work,'workspace.json'),'utf8').includes(password));
  await page.locator('#tree').getByText('Production').waitFor();
  await click('Утиліти');
  await page.getByRole('combobox',{ name:'Утиліти',exact:true }).selectOption('shaText');
  await page.getByPlaceholder('Текст',{ exact:true }).fill('abc');
  await click('Перевірити');
  await page.getByText(/BA7816BF8F01CFEA/).waitFor();
  await click('Зібрати діагностику');
  await click('Переглянути');
  await click('Приховати секрети');
  await click('Зберегти ZIP');
  await wait('Збережено');
  assert.equal(readFileSync(join(work,'received.bin')).subarray(0,2).toString(),'PK');
  await click('Готово');
  await page.keyboard.press('Escape');
  await click('Імпорт і експорт');
  await click('Експортувати JSON');
  await wait('Збережено');
  const portable = JSON.parse(readFileSync(join(work,'received.bin'),'utf8'));
  assert.equal(portable.profiles[0].name,'web-01');
  assert.equal(portable.hosts,undefined);
  writeFileSync(join(work,'payload.bin'),'Host lab-01\n User test\n HostName lab.example.test\n');
  await click('Імпортувати SSH config');
  await click('Імпортувати');
  await page.locator('#tree').getByText('lab-01').waitFor();
  await page.keyboard.press('Control+Comma');
  await page.getByRole('combobox',{ name:'Мова' }).selectOption('en');
  await page.locator('dialog[open]').getByText('Settings',{ exact:true }).waitFor();
  await page.keyboard.press('Escape');
  await page.getByRole('textbox',{name:'Quick connect',exact:true}).waitFor();
  await click('Connections');
  await page.locator('#tree').getByText('web-01').click({button:'right'});
  await menu('Profile settings');
  await page.getByPlaceholder('Ask at sign-in').fill(password);
  await click('Save');
  const master = randomBytes(20).toString('hex');
  await page.getByPlaceholder('Master password',{exact:true}).fill(master);
  await page.getByPlaceholder('Confirm master password',{exact:true}).fill(master);
  await page.locator('dialog').last().locator('.primary').click();
  await page.locator('dialog').first().waitFor({state:'detached'});
  await page.locator('#tree').getByText('web-01').dblclick();
  await page.locator('.tab.active').getByText('Connected').waitFor();
  assert.equal(await page.locator('input[type=password]').count(),0);
  for (const file of ['workspace.json','credentials.v1','events.jsonl']) {
    const bytes = readFileSync(join(work,file));
    assert.ok(!bytes.includes(password) && !bytes.includes(master));
  }
  await click('Passwords');
  await click('Forget password');
  await page.locator('dialog').last().locator('.danger').click();
  await page.getByText('Save a password in a profile or at sign-in.').waitFor();
  await page.keyboard.press('Escape');
  await page.locator('#tree').getByText('web-01').click({button:'right'});
  await menu('Profile settings');
  await page.locator('dialog select:visible').first().selectOption('key');
  writeFileSync(join(work,'payload.bin'),key);
  await click('Browse');
  await click('Save');
  await page.locator('dialog').first().waitFor({state:'detached'});
  assert.equal(JSON.parse(readFileSync(join(work,'workspace.json'))).profiles.find(p => p.name === 'web-01').keyPath,join(work,'payload.bin'));
  await page.locator('#tree').getByText('web-01').dblclick();
  await page.locator('.tab.active').getByText('Connected').waitFor();
  assert.equal(await page.locator('input[type=password]').count(),0);
  await page.locator('#tabs > button').click();
  await page.locator('.launchers button').nth(1).click();
  await page.getByPlaceholder('Name',{exact:true}).fill('desktop-lab');
  await page.locator('dialog .fields input').nth(1).fill('localhost');
  assert.equal(await page.locator('dialog .fields input').nth(2).inputValue(),'3389');
  await page.locator('dialog .fields input').nth(3).fill('fixture');
  await click('Save and connect');
  await page.locator('.remoteDesktop').waitFor();
  await page.locator('dialog input[type=password]').waitFor();
  await page.locator('dialog').getByRole('button',{name:'Cancel',exact:true}).click();
  await page.locator('.tab.active').getByText('Disconnected').waitFor();
  await page.locator('.tab.active button.icon').click();
  assert.equal(await page.locator('.remoteDesktop').count(),0);
  assert.deepEqual(errors,[]);
  console.log('PASS · profile → SSH → trust → terminal → SFTP → restart, 3 widths × 2 themes, split sessions, bindings, session recording, diagnostics, exchange and languages');
} catch (error) {
  if (process.env.GITHUB_ACTIONS) {
    const location = error.stack.split('\n').find(line => line.includes('/tests/ui.mjs:'));
    const summary = error.message.split('\n')[0].slice(0,180);
    console.error('::error::' + summary + ' ' + (location || '') + ' ' + errors.slice(0,2).join(' '));
  }
  throw error;
} finally {
  host?.stdin.end();
  server.stdin.end();
  await browser.close();
  rmSync(root,{ recursive:true,force:true });
}
