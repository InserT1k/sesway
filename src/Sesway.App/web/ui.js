const bridge = window.chrome.webview;
const pending = new Map();
let sequence = 0;
let language;
let translations;
let shared = [];
export let state;
// What the host system supports (Windows, Linux, macOS). Filled before the first render.
export let system = { os:'windows', wsl:true, hello:true, capturePrivacy:true, elevate:true, offlineUpdate:true, embeddedRdp:true, fileDrop:true, remoteKeys:false };
export let colors;
export const $ = selector => document.querySelector(selector);
// A key may have a variant for one system, e.g. "external.linux", used there instead of the Windows text.
export const t = key => translations[language][key + '.' + system.os] ?? translations[language][key] ?? key;
export const date = value => new Date(value).toLocaleString(language);
export const post = data => bridge.postMessage(data);

export function call(op, payload = {}) {
  return new Promise((resolve, reject) => {
    const seq = ++sequence;
    const message = { op, seq, ...payload };
    // Whole documents from the editor are long; Controller.MessageLimit in C# is a little above this.
    const document = op === 'writeDocument' || op === 'saveText';
    if (JSON.stringify(message).length > (document ? 47000000 : 1900000)) return reject(document ? 'tooLarge' : 'invalid');
    pending.set(seq, { resolve, reject });
    post(message);
  });
}

bridge.addEventListener('message', ({ data }) => {
  if (data.seq) {
    const callback = pending.get(data.seq);
    if (!callback) return;
    pending.delete(data.seq);
    if (data.error) callback.reject(data.error);
    else callback.resolve(data.data);
  } else {
    window.dispatchEvent(new CustomEvent('session', { detail: data }));
  }
});

export async function init() {
  const read = name => fetch(name + '.json').then(response => response.json());
  const [uk, en, palette] = await Promise.all(['uk', 'en', 'tokens'].map(read));
  colors = palette;
  translations = { uk, en };
  system = { ...system,...await call('platform') };
  document.documentElement.dataset.os = system.os;
  shared = (await call('sharedProfiles')).map(profile => ({ ...profile,shared:true }));
  await update('load');
}

export async function update(op, payload) {
  state = await call(op, payload);
  const managedIds = new Set(shared.map(p => p.id));
  state.profiles = [...state.profiles.filter(p => !managedIds.has(p.id)),...shared];
  language = state.language;
  document.documentElement.lang = language;
  document.body.classList.remove('light','dark');
  document.body.classList.add(state.theme);
  document.body.classList.toggle('compactMode',preference('display',{}).compact === true);
  for (const [key, color] of Object.entries(colors[state.theme]))
    if (key !== 'ansi') document.body.style.setProperty('--' + key.replaceAll('.', '-'), color);
  for (const key of ['sidebar','files']) document.body.style.setProperty('--' + key, state[key] + 'px');
  window.dispatchEvent(new Event('workspace'));
}

export function preference(key,initial = []) {
  try { return JSON.parse(state.preferences?.[key]) ?? initial; } catch { return initial; }
}
export async function remember(name,data) {
  const value = JSON.stringify(data);
  await call('preference',{name,value});
  state.preferences ??= {};
  state.preferences[name] = value;
}
export function settings(changes) {
  const { theme, language, darkTerminal, pasteProtection, sidebar, files } = state;
  return update('settings', { theme, language, darkTerminal, pasteProtection, sidebar, files, bindings:state.bindings, ...changes });
}

export function el(tag, className = '', ...children) {
  const node = document.createElement(tag);
  node.className = className;
  node.append(...children);
  return node;
}

export function icon(name) {
  return lucide.createElement(lucide.icons[name]);
}

// Sesway mark: a route between two sessions. Same geometry as docs/brand/sesway-mark-small.svg.
const mark = [['path',{d:'M17.6 6.6h-7.5a2.7 2.7 0 0 0 0 5.4h3.8a2.7 2.7 0 0 1 0 5.4H6.4'}]];
export function logo() {
  const node = lucide.createElement(mark);
  node.classList.add('mark');
  return node;
}

export function button(key, action, symbol, className = '', shortcut = '') {
  const b = el('button', className);
  if (shortcut && state?.bindings[key]) shortcut = state.bindings[key];
  b.type = 'button';
  b.title = t(key) + (shortcut ? ' · ' + shortcut : '');
  b.setAttribute('aria-label', b.title);
  if (symbol) b.append(icon(symbol));
  if (!b.classList.contains('icon')) b.append(t(key));
  b.onclick = action;
  return b;
}

export function input(key, value = '', type = 'text') {
  const field = el('input');
  field.type = type;
  field.value = value;
  field.placeholder = t(key);
  field.setAttribute('aria-label', t(key));
  field.maxLength = 1024;
  field.autocomplete = 'off';
  field.spellcheck = false;
  return field;
}

let fading;
// Errors stay until closed. Good news (done = true) is not red and leaves on its own.
export function notify(error,done = false) {
  clearTimeout(fading);
  const dialog = [...document.querySelectorAll('dialog[open] form')].at(-1);
  if (dialog && error && error !== 'cancelled') {
    dialog.querySelector('.notice')?.remove();
    dialog.prepend(el('p',(done ? 'accent' : 'error')+' notice',t(error)));
    return;
  }
  const bar = $('#notice');
  bar.hidden = !error || error === 'cancelled';
  bar.classList.toggle('done',done);
  if (!bar.hidden && done) fading = setTimeout(notify,6000);
  if (!bar.hidden) bar.replaceChildren(el('span','',t(error)), button('close', () => notify(), 'X', 'icon'));
}
window.addEventListener('unhandledrejection', event => notify(typeof event.reason === 'string' ? event.reason : 'failed'));

export function modal(title, content, actions, focus, validate) {
  const dialog = el('dialog');
  const buttons = el('div','buttons');
  const form = el('form','',el('h2','',t(title)), ...content, buttons);
  form.noValidate = true;
  dialog.setAttribute('aria-label', t(title));
  dialog.append(form);
  document.body.append(dialog);
  let submitting = false;
  for (const [label, value, style] of actions) {
    const b = button(label, () => dialog.close(value), null, style);
    if ((style === 'primary' || style === 'submit') && validate) {
      b.value = value;
      b.type = 'submit';
      b.onclick = null;
      form.onsubmit = async event => {
        event.preventDefault();
        if (submitting) return;
        submitting = true;
        const choice = event.submitter?.value || value;
        for (const control of buttons.children) control.disabled = true;
        form.setAttribute('aria-busy','true');
        try { if (await validate()) dialog.close(choice); }
        finally {
          submitting = false;
          for (const control of buttons.children) control.disabled = false;
          form.removeAttribute('aria-busy');
        }
      };
    }
    buttons.append(b);
  }
  if (!form.onsubmit) form.onsubmit = event => event.preventDefault();
  dialog.showModal();
  dialog.addEventListener('cancel', event => { if (submitting) event.preventDefault(); });
  (focus || buttons.firstChild).focus();
  return new Promise(resolve => {
    dialog.onclose = () => {
      dialog.remove();
      resolve(dialog.returnValue);
    };
  });
}

export async function confirmAction(title, text, label) {
  return (await modal(title, [el('pre','',text)], [['cancel',''],[label,'yes','danger']])) === 'yes';
}

// Secondary filters behind one funnel button. The selects stay ordinary <select> elements with their own
// change handlers; the button only shows how many of them differ from their starting value.
export function filterMenu(fields) {
  const toggle = el('button','icon filterToggle',icon('Funnel'));
  const count = el('span','filterCount');
  const panel = el('div','filterPanel');
  const rows = fields.map(field => {
    field.dataset.initial ??= field.value;
    return el('label','filterField',el('span','',field.getAttribute('aria-label') || ''),field);
  });
  toggle.type = 'button';
  toggle.title = t('filters');
  toggle.setAttribute('aria-label',t('filters'));
  toggle.setAttribute('aria-haspopup','dialog');
  toggle.setAttribute('aria-expanded','false');
  toggle.append(count);
  panel.popover = 'auto';
  panel.setAttribute('role','dialog');
  panel.setAttribute('aria-label',t('filters'));
  const reset = button('resetFilters',() => {
    for (const field of fields) if (field.value !== field.dataset.initial) {
      field.value = field.dataset.initial;
      field.dispatchEvent(new Event('change'));
    }
    update();
  },'FilterX','link');
  panel.append(...rows,el('div','filterFoot',reset));
  function update() {
    rows.forEach((row,i) => { row.hidden = fields[i].hidden; });
    const active = fields.filter(field => !field.hidden && field.value !== field.dataset.initial).length;
    count.textContent = active || '';
    count.hidden = !active;
    toggle.classList.toggle('accent',active > 0);
    reset.disabled = !active;
    return active;
  }
  for (const field of fields) field.addEventListener('change',update);
  toggle.onclick = () => panel.togglePopover();
  panel.addEventListener('toggle',event => {
    const open = event.newState === 'open';
    toggle.setAttribute('aria-expanded',open);
    if (!open) return;
    update();
    const box = toggle.getBoundingClientRect();
    panel.style.top = Math.min(box.bottom + 6,innerHeight - panel.offsetHeight - 8) + 'px';
    panel.style.left = Math.max(8,Math.min(box.right - panel.offsetWidth,innerWidth - panel.offsetWidth - 8)) + 'px';
    (rows.find(row => !row.hidden)?.querySelector('select'))?.focus();
  });
  const node = el('span','filterMenu',toggle,panel);
  update();
  return { node,update,reset:() => reset.click(),active:() => update() };
}
