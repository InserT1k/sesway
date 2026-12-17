import { transfers } from './transfers.js';
import { $, el, t, button, input, icon, call, post, modal, confirmAction, notify, state, colors, date, update } from './ui.js';
import { showFiles, hideFiles, toggleFiles, refreshFiles } from './files.js';

const tabs = new Map();
export let active;
let prompts = Promise.resolve();
let companion;
let orientation = '';
export function split(direction) {
  if (direction && tabs.size < 2) return notify('splitHint');
  orientation = direction;
  companion = direction ? [...tabs.values()].reverse().find(t => t !== active) : null;
  renderTabs();
}

export function switchPane() {
  if (!companion || innerWidth <= 768) return false;
  activate(companion);
  return true;
}

export async function rename() {
  if (!active) return;
  const field = input('name',active.label || active.profile.name);
  if (await modal('rename',[field],[['cancel',''],['save','ok','primary']],field,() => !!field.value.trim())) {
    active.label = field.value.trim();
    renderTabs();
  }
}

export async function saveBuffer() {
  const buffer = active.term.buffer.active;
  const lines = [];
  let size = 0;
  for (let i = 0; i < buffer.length; i++) {
    const row = buffer.getLine(i);
    const text = row.translateToString(true);
    if (i && !row.isWrapped) lines.push('\n');
    size += text.length;
    if (size > 900000) return notify('invalid');
    lines.push(text);
  }
  await call('saveText',{ text:lines.join('') });
}

function theme() {
  const palette = colors[state.darkTerminal ? 'dark' : state.theme];
  const names = ['black','red','green','yellow','blue','magenta','cyan','white',
    'brightBlack','brightRed','brightGreen','brightYellow','brightBlue','brightMagenta','brightCyan','brightWhite'];
  return {
    background: palette['surface.1'], foreground: palette['text.primary'],
    cursor: palette.accent, selectionBackground: palette['selection.bg'],
    ...Object.fromEntries(names.map((name, i) => [name, palette.ansi[i]]))
  };
}

export function status() {
  const tab = active;
  if (!tab) return $('footer').replaceChildren(icon('CircleCheck'), t('ready'));
  const seconds = Math.floor((Date.now() - tab.started) / 1000);
  const elapsed = [Math.floor(seconds/3600), Math.floor(seconds/60)%60, seconds%60]
    .map(n => String(n).padStart(2,'0')).join(':');
  const { profile, term } = tab;
  const parts = [t(tab.status), profile.user + '@' + profile.host + ':' + profile.port, tab.algorithms,
    tab.status === 'connected' && elapsed, term.cols + '×' + term.rows, 'UTF-8'];
  $('footer').replaceChildren(icon('Terminal'), parts.filter(Boolean).join('   ·   '));
}
setInterval(status, 1000);

export function renderTabs() {
  $('#tabs').replaceChildren();
  const divided = companion && innerWidth > 768;
  $('#panes').className = divided ? orientation : '';
  $('#tabs').hidden = tabs.size === 0;
  $('#empty').hidden = tabs.size > 0;
  for (const tab of tabs.values()) {
    const current = tab === active;
    const select = button(tab.label || tab.profile.name, () => activate(tab), 'Terminal', '');
    select.replaceChildren(icon('Terminal'), el('span','cut',tab.label || tab.profile.name),
      el('small', '', t(tab.status)));
    const group = el('div', current ? 'tab active' : 'tab', select,
      button('close', () => closeTab(tab), 'X', 'icon','Ctrl+W'));
    $('#tabs').append(group);
    if (current) group.scrollIntoView({ block:'nearest', inline:'nearest' });
    tab.pane.hidden = !current && !(divided && tab === companion);
    tab.pane.classList.toggle('current',current);
    tab.term.options.theme = theme();
    tab.banner.replaceChildren();
    if (tab.status === 'disconnected') {
      tab.banner.append(el('span','cut grow', t(tab.error)),
        button('reconnect', () => connect(tab), 'RotateCw'));
    } else if (tab.status === 'connecting') {
      tab.banner.append(el('span','grow',t('connecting')),button('cancel', () => closeTab(tab), 'X'));
    }
    tab.banner.hidden = !tab.banner.childElementCount;
  }
  status();
}

function activate(tab) {
  if (tab === companion) companion = active;
  active = tab;
  hideFiles();
  renderTabs();
  if (tab) {
    tab.fit.fit();
    tab.term.focus();
    if (tab.filesOpen) showFiles(tab);
  }
  window.dispatchEvent(new Event('activeTab'));
}

export async function closeTab(tab) {
  if (!tab) return;
  if (tab.status === 'connected' && !await confirmAction('closeOne', tab.profile.name, 'close')) return;
  if (companion === tab || active === tab) companion = null;
  tabs.delete(tab.id);
  tab.observer.disconnect();
  tab.term.dispose();
  tab.pane.remove();
  if (active === tab) activate([...tabs.values()].at(-1));
  else renderTabs();
  await call('close', { id:tab.id });
}

export function cycle(backwards) {
  const list = [...tabs.values()];
  if (list.length) activate(list[(list.indexOf(active) + (backwards ? -1 : 1) + list.length) % list.length]);
}

async function trust({ endpoint, presented, old }) {
  const print = key => el('pre','', [key.algorithm, key.sha256, 'MD5:' + key.md5].join('\n'));
  const contents = [el('strong','mono',endpoint), el('p',old ? 'warning' : '', t(old ? 'risk' : 'verify'))];
  const actions = [['cancel','']];
  if (old) {
    contents.push(el('strong','',t('previous') + ' · ' + date(old.saved)),print(old));
    actions.push(['replace','replace','danger']);
  } else {
    actions.push(['once','once'],['remember','save','primary']);
  }
  contents.push(el('strong','',t('presented')),print(presented));
  const choice = await modal(old ? 'changed' : 'trust', contents, actions);
  if (choice === 'replace' && !await confirmAction('confirmReplace',endpoint + '\n' + presented.sha256,'replace')) return '';
  return choice;
}

async function prompt(tab, kind, data) {
  if (kind === 'trust') return trust(data);
  const field = input(kind, '', 'password');
  const label = tab.profile.user + '@' + tab.profile.host + ':' + tab.profile.port;
  const body = [el('strong','mono',label)];
  if (kind === 'challenge') body.push(el('pre','',data));
  body.push(field);
  const result = await modal(kind,body,[['cancel',''],['connect','submit','primary']],field,() => true);
  const value = result ? ':' + field.value : '';
  field.value = '';
  return value;
}

window.addEventListener('session', event => {
  const { id, kind, key, data } = event.detail;
  const tab = tabs.get(id);
  const reply = (value = '') => post({ op:'reply',key,value });
  if (!tab) return;
  switch (kind) {
    case 'connected':
      tab.algorithms = data.algorithms;
      tab.started = Date.now();
      tab.status = kind;
      tab.files = data.files;
      renderTabs();
      resize(tab);
      if (active === tab) tab.term.focus();
      update('load');
      break;
    case 'output':
      tab.term.write(Uint8Array.from(atob(data), c => c.charCodeAt(0)), reply);
      break;
    case 'progress':
      tab.queue?.progress(data);
      break;
    default:
      prompts = prompts.then(async () => {
        if (!tabs.has(id)) return;
        try { reply(await prompt(tab, kind, data)); }
        catch { reply(); }
      });
  }
});

async function connect(tab) {
  tab.queue?.panel.remove();
  tab.queue = transfers(tab, () => refreshFiles(tab));
  tab.pane.append(tab.queue.panel);
  tab.status = 'connecting';
  tab.files = false;
  tab.filesOpen = false;
  tab.algorithms = '';
  tab.path = tab.profile.directory || '.';
  tab.entries = null;
  if (tab.error) tab.term.writeln('');
  else tab.term.reset();
  activate(tab);
  const { cols, rows } = tab.term;
  try {
    await call('connect', { id:tab.id, profile:tab.profile, cols, rows });
    tab.error = 'disconnected';
  } catch (error) { tab.error = error; }
  if (!tabs.has(tab.id)) return;
  tab.status = 'disconnected';
  window.dispatchEvent(new Event('activeTab'));
  tab.filesOpen = false;
  if (active === tab) hideFiles();
  renderTabs();
}

function resize({ id, status, term }) {
  if (status === 'connected') call('resize',{ id, cols:term.cols, rows:term.rows });
}

export async function paste(tab, text) {
  if (tab.status !== 'connected' || !text) return;
  if (text.length > 200000) return notify('invalid');
  if (/[\x00-\x1f\x7f-\x9f]/.test(text)) {
    const preview = text.replace(/[\x00-\x1f\x7f-\x9f]/g, c => '⟨' + c.charCodeAt(0).toString(16) + '⟩' + (c === '\n' ? '\n' : ''));
    if (!await confirmAction('paste',preview,'insert')) return;
  }
  if (active === tab) tab.term.paste(text);
}

export async function search(tab) {
  const query = input('search');
  const match = input('case','','checkbox');
  const result = el('p');
  await modal('search',[query,el('label','row',match,t('case')),result],
    [['close',''],['next','next','primary']],query,() => {
      const found = tab.search.findNext(query.value,{ caseSensitive:match.checked });
      result.textContent = found ? '' : t('nothing');
      return false;
    });
  tab.term.focus();
}

export function openTab(profile) {
  const term = new Terminal({
    theme:theme(), fontFamily:'"Cascadia Mono", Consolas, monospace', fontSize:13,
    scrollback:profile.scrollback ?? 10000, allowProposedApi:false,
    linkHandler: { activate() {}, allowNonHttpProtocols:false }
  });
  const fit = new FitAddon.FitAddon();
  const finder = new SearchAddon.SearchAddon();
  term.loadAddon(fit);
  term.loadAddon(finder);
  const screen = el('div','terminal');
  const banner = el('div','row');
  const pane = el('div','pane',banner,screen);
  $('#panes').append(pane);
  $('#empty').hidden = true;
  term.open(screen);
  const id = crypto.randomUUID();
  const tab = { id, term, fit, search:finder, profile, pane, banner, started:Date.now() };
  tabs.set(id,tab);
  screen.addEventListener('focusin', () => {
    if (active !== tab && companion === tab) activate(tab);
  });
  tab.observer = new ResizeObserver(() => { if (screen.clientWidth && screen.clientHeight) fit.fit(); });
  tab.observer.observe(screen);
  term.onResize(() => resize(tab));
  term.onBell(() => {
    pane.classList.add('bell');
    setTimeout(() => pane.classList.remove('bell'),180);
  });
  term.onData(text => {
    if (tab.status === 'connected') call('input', { id, text });
  });
  screen.addEventListener('paste', event => {
    event.preventDefault();
    event.stopImmediatePropagation();
    paste(tab,event.clipboardData.getData('text'));
  }, true);
  screen.oncontextmenu = async event => {
    event.preventDefault();
    await paste(tab,await call('clipboard'));
  };
  screen.addEventListener('wheel', event => {
    if (!event.ctrlKey) return;
    event.preventDefault();
    term.options.fontSize = Math.max(8, Math.min(36, term.options.fontSize - Math.sign(event.deltaY)));
    fit.fit();
  }, { capture:true, passive:false });
  term.attachCustomKeyEventHandler(event => {
    if (event.ctrlKey && event.key === '0') {
      term.options.fontSize = 13;
      fit.fit();
      return false;
    }
    return !(event.ctrlKey && event.shiftKey);
  });
  connect(tab);
}

export function shortcut(code) {
  if (!active) return;
  switch (code) {
    case 'KeyS': toggleFiles(active); break;
    case 'KeyC':
      if (active.term.hasSelection()) call('copy',{ text:active.term.getSelection() });
      break;
    case 'KeyV': call('clipboard').then(text => paste(active,text)); break;
    case 'KeyF': search(active); break;
  }
}
