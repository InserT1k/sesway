import { tools, logViewer } from './tools.js';
import { keyManager } from './keys.js';
import { exchange } from './exchange.js';
import { $, el, t, call, icon, button, input, modal, confirmAction, notify, state, settings, update, post, init, date } from './ui.js';
import { active, openTab, restoreLayout, setSessionPolicy, renderTabs, split, switchPane, rename, saveBuffer, recordSession, closeTab, cycle, shortcut } from './sessions.js';
import { toggleFiles, hideFiles, showFiles } from './files.js';

const policy = await call('policy');
setSessionPolicy(policy);
const build = await fetch('build.json').then(response => response.json());
const side = $('#side');
const filter = $('#filter');
const compact = matchMedia('(max-width:768px)');
const collapsed = new Set();
let selected;
let quick;
let headerValue = '';

function launch(profile) {
  if ((profile.rdp && policy.disableRdp) || (profile.powerShell && policy.disablePowerShell)) return notify('managedPolicy');
  if (compact.matches) side.hidden = true;
  notify();
  if (profile.rdp) update('rdp',{ profile });
  else openTab(profile);
}

function quickField() {
  const field = input('example');
  field.className = 'grow mono';
  field.setAttribute('aria-label', t('quick'));
  const go = () => {
    const match = /^([^@\s]+)@(\[[0-9a-f:]+\]|[\p{L}\d.-]+)(?::(\d{1,5}))?$/iu.exec(field.value.trim());
    if (!match || Number(match[3]) > 65535 || Number(match[3]) === 0) {
      notify('quickError');
      field.focus();
      return;
    }
    const host = match[2].replace(/[\[\]]/g,'');
    const profile = { name:field.value.trim(), user:match[1], host, port:Number(match[3] ?? 22), auth:'password' };
    field.value = headerValue = '';
    launch(profile);
  };
  field.onkeydown = event => { if (event.key === 'Enter') go(); };
  return [field,button('connect',go,'ArrowRight','icon','Enter')];
}

function select(options, value) {
  const field = el('select');
  for (const [name,text] of Object.entries(options)) field.add(new Option(text,name));
  field.value = value;
  return field;
}

async function edit(profile = {}) {
  if (policy.disableProfiles || profile.shared) return notify('managedPolicy');
  const fields = el('div','fields');
  const advanced = el('div','fields');
  const details = el('details','',el('summary','',t('advanced')),advanced);
  const controls = {};
  const errors = {};
  function add(parent, key, fallback = '', range = null, wide = false) {
    const value = profile[key] ?? fallback;
    const field = key === 'auth' ? select({ password:t('password'), key:t('key'), managed:t('managed'), agent:t('agent'), interactive:t('interactive') },value)
      : input(key,value,range ? 'number' : 'text');
    if (range) [field.min, field.max] = range;
    field.required = range != null || ['name','host','user'].includes(key);
    controls[key] = field;
    errors[key] = el('small','error');
    parent.append(el('label',wide ? 'wide' : '',t(key),field,errors[key]));
  }
  add(fields,'name','',null,true);
  add(fields,'host');
  add(fields,'port',22,[1,65535]);
  add(fields,'user');
  add(fields,'auth','password');
  const keys = await call('keys');
  const managed = select(Object.fromEntries(keys.map(k => [k.id,k.name + ' · ' + k.fingerprint.slice(7,18)])),profile.keyId ?? keys[0]?.id);
  const keyField = el('label','wide',t('managed'),managed);
  fields.append(keyField);
  controls.auth.onchange = () => { keyField.hidden = controls.auth.value !== 'managed' || kind.value !== 'ssh'; };
  add(fields,'group');
  add(fields,'environment');
  add(advanced,'tags');
  add(advanced,'note');
  add(advanced,'directory','.',null,true);
  add(advanced,'keepAlive',30,[0,3600]);
  add(advanced,'timeout',20,[1,300]);
  add(advanced,'scrollback',10000,[100,100000],true);
  add(advanced,'startupCommand','',null,true);
  const terminal = select({ 'xterm-256color':'xterm-256color',xterm:'xterm',vt100:'vt100' },
    profile.terminalType || 'xterm-256color');
  const terminalField = el('label','wide',t('terminalType'),terminal);
  const retry = input('retryAuto','','checkbox');
  retry.checked = !!profile.retryAuto;
  const legacy = input('legacy','','checkbox');
  legacy.checked = !!profile.legacy && !policy.disableLegacy;
  legacy.disabled = policy.disableLegacy;
  const sshOptions = el('div','fields wide',terminalField,
    el('label','row wide',retry,t('retryAuto')),el('label','row wide',legacy,t('legacy') + (legacy.disabled ? ' · ' + t('managedPolicy') : '')),
    el('p','hint wide',t('legacyWarning')));
  advanced.append(sshOptions);
  const ps = profile.powerShell;
  const protocol = profile.rdp ? 'rdp' : ps ? (ps.remote ? 'remotePS' : 'localPS') : 'ssh';
  const kind = select({ ssh:'SSH', rdp:'RDP', localPS:t('localPS'), remotePS:t('remotePS') },protocol);
  for (const option of kind.options) {
    option.disabled = option.value === 'rdp' ? policy.disableRdp : option.value.endsWith('PS') && policy.disablePowerShell;
    if (option.disabled) option.text += ' · ' + t('managedPolicy');
  }
  const shell = select({ auto:t('auto'),pwsh:'pwsh.exe',powershell:'powershell.exe' },ps?.shell || 'auto');
  const folder = input('folder',ps?.folder);
  const ssl = input('ssl','','checkbox');
  ssl.checked = ps?.ssl ?? true;
  const auth = select({ Default:'Default',Kerberos:'Kerberos',Negotiate:'Negotiate' },ps?.authentication || 'Default');
  const config = input('configuration',ps?.configuration);
  const remoting = el('div','fields wide',el('label','',t('authentication'),auth),
    el('label','',t('configuration'),config),el('label','row wide',ssl,t('ssl')));
  const shellForm = el('div','fields',el('label','',t('folder'),folder),el('label','',t('shell'),shell),remoting);
  ssl.onchange = () => { controls.port.value = ssl.checked ? 5986 : 5985; };
  const remote = el('div','fields');
  const options = {};
  const model = { domain:'',gateway:'',screen:'full',width:1280,height:800,clipboard:false,drives:false,admin:false,...profile.rdp };
  for (const [name,value] of Object.entries(model)) {
    const checkbox = typeof value === 'boolean';
    const field = name === 'screen' ? select({ full:t('full'),window:t('window'),multi:t('multi') },value)
      : input(name,value,checkbox ? 'checkbox' : typeof value === 'number' ? 'number' : 'text');
    if (checkbox) field.checked = value;
    if (field.type === 'number') { field.min = 200; field.max = 8192; field.required = true; }
    options[name] = field;
    remote.append(checkbox ? el('label','row wide',field,t(name)) : el('label','',t(name),field));
  }
  function toggleProtocol() {
    controls.auth.onchange();
    remote.hidden = kind.value !== 'rdp';
    shellForm.hidden = !kind.value.endsWith('PS');
    remoting.hidden = kind.value !== 'remotePS';
    controls.user.parentElement.hidden = !shellForm.hidden;
    controls.host.parentElement.hidden = controls.port.parentElement.hidden = kind.value === 'localPS';
    controls.scrollback.parentElement.hidden = !remote.hidden;
    sshOptions.hidden = kind.value !== 'ssh';
    for (const key of ['auth','directory','keepAlive','timeout','startupCommand'])
      controls[key].parentElement.hidden = kind.value !== 'ssh';
  }
  kind.onchange = () => { toggleProtocol(); controls.port.value = kind.value === 'remotePS' ? (ssl.checked ? 5986 : 5985) : remote.hidden ? 22 : 3389; };
  toggleProtocol();
  const generalError = el('p','error');
  const result = await modal(profile.id ? 'edit' : 'new',[el('label','',t('type'),kind),fields,remote,shellForm,details,generalError],
    [['cancel',''],['save','save','primary']],controls.name,async () => {
      const next = { ...profile,rdp:null,powerShell:null,keyId:null };
      next.retryAuto = !sshOptions.hidden && retry.checked;
      next.legacy = !sshOptions.hidden && legacy.checked;
      next.terminalType = terminal.value;
      if (!keyField.hidden) {
        if (!managed.value) { errors.auth.textContent = t('keyAbsent'); return false; }
        next.keyId = managed.value;
      }
      if (kind.value !== 'ssh') controls.auth.value = 'password';
      if (!shellForm.hidden) {
        next.powerShell = { shell:shell.value,folder:folder.value,remote:!remoting.hidden,
          ssl:ssl.checked,authentication:auth.value,configuration:config.value.trim() };
        controls.user.value = 'PowerShell';
        if (remoting.hidden) controls.host.value = 'localhost';
      }
      if (!remote.hidden) {
        next.rdp = {};
        for (const [name,field] of Object.entries(options)) {
          if (!field.reportValidity()) return false;
          next.rdp[name] = field.type === 'checkbox' ? field.checked :
            field.type === 'number' ? Number(field.value) : field.value.trim();
        }
      }
      let invalid;
      for (const [name,field] of Object.entries(controls)) {
        const value = field.value.trim();
        next[name] = field.type === 'number' ? Number(value) : value;
        const bad = !field.validity.valid || (field.required && !value) ||
          (name === 'host' && !/^[\p{L}\d.:_-]+$/u.test(value));
        errors[name].textContent = bad ? t('invalid') : '';
        if (bad) invalid ??= field;
      }
      if (invalid) {
        if (advanced.contains(invalid)) details.open = true;
        invalid.focus();
        return false;
      }
      try {
        await update('save',{ profile:next });
        selected = state.profiles.find(p => p.name === next.name);
        return true;
      } catch (error) {
        const target = error === 'duplicateName' ? errors.name : generalError;
        target.textContent = t(error);
        return false;
      }
    });
  if (result) renderTree();
}

function renderTree() {
  const query = filter.value.trim().toLowerCase();
  const tree = $('#tree');
  const groups = new Map();
  function add(group, profile) {
    if (!groups.has(group)) groups.set(group,[]);
    groups.get(group).push(profile);
  }
  for (const profile of state.profiles.toSorted((a,b) => a.name.localeCompare(b.name,state.language))) {
    if (![profile.name,profile.host,profile.tags,profile.note,profile.group,profile.environment]
      .some(text => text.toLowerCase().includes(query))) continue;
    if (profile.favorite) add(t('favorite'),profile);
    add(profile.group || profile.environment || t('all'),profile);
  }
  tree.replaceChildren();
  if (!groups.size) tree.append(el('p','hint',t(query ? 'nothing' : 'none')));
  for (const [name,profiles] of groups) {
    const group = el('details','',el('summary','',name,el('span','',profiles.length)));
    group.open = !!query || !collapsed.has(name);
    group.ontoggle = () => {
      if (!query) group.open ? collapsed.delete(name) : collapsed.add(name);
    };
    for (const profile of profiles) {
      const label = el('span','',profile.name);
      const start = profile.name.toLowerCase().indexOf(query);
      if (query && start >= 0) label.replaceChildren(profile.name.slice(0,start),
        el('mark','',profile.name.slice(start,start+query.length)),profile.name.slice(start+query.length));
      const row = el('button','item',icon(profile.shared ? 'LockKeyhole' : profile.favorite ? 'Star' : profile.rdp ? 'Monitor' : profile.powerShell ? 'Terminal' : 'Server'),label,
        el('small','',profile.environment));
      row.title = profile.user + '@' + profile.host + ':' + profile.port + (profile.shared ? ' · '+t('managedPolicy') : '');
      row.classList.toggle('active', (selected?.id ?? active?.profile.id) === profile.id);
      row.onclick = () => {
        selected = profile;
        for (const item of tree.querySelectorAll('.item')) item.classList.toggle('active',item === row);
        actions();
      };
      row.ondblclick = () => launch(profile);
      row.onkeydown = event => {
        if (event.key === 'Enter') { event.preventDefault(); launch(profile); }
      };
      group.append(row);
    }
    tree.append(group);
  }
  actions();
}

function actions() {
  const profile = selected;
  const bar = $('#actions');
  bar.replaceChildren();
  if (!profile) return;
  bar.append(
    button('connect', () => launch(profile),'Play','icon'),
    button('edit', () => edit(profile),'Pencil','icon'),
    button('copy', () => edit({ ...profile,id:undefined,name:profile.name + ' (2)' }),'Copy','icon'),
    button('favorite', () => update('save',{ profile:{ ...profile,favorite:!profile.favorite } }),
      profile.favorite ? 'StarOff' : 'Star','icon'),
    button('remove',async () => {
      if (await confirmAction('remove',profile.name,'remove')) await update('remove',{ profileId:profile.id });
    },'Trash2','icon'));
  if (profile.shared || policy.disableProfiles) bar.replaceChildren(bar.firstChild);
  if (profile.shared) bar.append(el('small','hint',t('managedPolicy')));
}

window.addEventListener('session',async ({ detail }) => {
  if (detail.kind !== 'updateReview') return;
  const { version,publisher } = detail.data;
  const ok = await confirmAction('updateReview',version + '\n' + publisher,'continue');
  post({ op:'reply',key:detail.key,value:ok ? 'yes' : '' });
});

async function offlineUpdate() {
  if (build.signature !== 'signed') return notify('updateSigned');
  if (await call('offlineUpdate')) post({ op:'quit' });
}

async function preferences() {
  const language = select({ uk:'Українська',en:'English' },state.language);
  const dark = input('darkTerminal','','checkbox');
  dark.checked = state.darkTerminal;
  const pasteGuard = input('pasteProtection','','checkbox');
  pasteGuard.checked = policy.forcePasteConfirmation || state.pasteProtection;
  pasteGuard.disabled = policy.forcePasteConfirmation;
  pasteGuard.onchange = () => settings({ pasteProtection:pasteGuard.checked });
  const updateButton = button('offlineUpdate',offlineUpdate,'Package');
  updateButton.disabled = policy.disableUpdates;
  const updateActions = el('div','row',updateButton);
  if (updateButton.disabled) updateActions.append(el('small','hint',t('managedPolicy')));
  const hosts = el('div');
  function known() {
    hosts.replaceChildren();
    if (!Object.keys(state.hosts).length) hosts.append(t('emptyKeys'));
    for (const [endpoint,key] of Object.entries(state.hosts)) {
      hosts.append(el('div','row',el('strong','grow cut',endpoint),button('remove',async () => {
        if (await confirmAction('remove',endpoint + '\n' + key.sha256,'remove')) {
          await update('forget',{ endpoint });
          known();
        }
      },'Trash2','icon')),el('pre','',key.algorithm + ' · ' + date(key.saved) + '\n' + key.sha256));
    }
  }
  known();
  language.onchange = async () => {
    await settings({ language:language.value });
    language.closest('dialog').close();
    preferences();
  };
  dark.onchange = () => settings({ darkTerminal:dark.checked });
  await modal('settings',[el('label','',t('language'),language),
    button('theme',toggleTheme,'SunMoon'),button('bindings',editBindings,'Keyboard'),el('label','row',dark,t('darkTerminal')),
    el('label','row',pasteGuard,t('pasteProtection') + (pasteGuard.disabled ? ' · ' + t('managedPolicy') : '')),
    el('h3','',t('known')),button('knownImport',async () => {
      if (!await confirmAction('knownImport',t('importWarning'),'import')) return;
      const before = Object.keys(state.hosts).length;
      await update('knownImport');
      known();
      hosts.prepend(el('p','accent',t('imported')+' · '+(Object.keys(state.hosts).length-before)));
    },'Import'),hosts,el('h3','',t('about')),el('p','','HostDesk ' + build.version + ' · ' + t(build.signature)),updateActions],[['close','']],language);

}

function toggleTheme() { return settings({ theme:state.theme === 'dark' ? 'light' : 'dark' }); }
function toggleSide() {
  side.hidden = !side.hidden;
  $('#left').hidden = side.hidden;
  if (!side.hidden) {
    if (compact.matches) hideFiles();
    filter.focus();
  }
}

function render() {
  selected = state.profiles.find(p => p.id === selected?.id);
  const bar = $('#bar');
  const [field,go] = quickField();
  quick = field;
  field.value = headerValue;
  field.oninput = () => { headerValue = field.value; };
  const files = button('files',() => toggleFiles(active),'FolderOpen','icon','Ctrl+Shift+S');
  files.disabled = !active?.files || active.status !== 'connected';
  if (active && files.disabled) files.title = t('noFiles');
  bar.replaceChildren(button('profiles',toggleSide,'PanelLeft','icon','Ctrl+B'),el('strong','','HostDesk'),
    field,go,el('div','space'),button('commands',palette,'Command','icon','Ctrl+Shift+P'),files,button('theme',toggleTheme,state.theme === 'dark' ? 'Sun' : 'Moon','icon','Ctrl+Shift+L'));
  if (active && !active.profile.id && !policy.disableProfiles) bar.append(button('save',() => edit(active.profile),'Save','icon'));
  for (const [op,symbol] of [['minimize','Minus'],['maximize','Square'],['quit','X']])
    bar.append(button(op === 'quit' ? 'close' : op,() => post({ op }),symbol,'icon caption'));

  const nav = $('nav');
  nav.replaceChildren(button('profiles',() => filter.focus(),'Server','icon'));
  nav.append(button('keys',keyManager,'KeyRound','icon'));
  const toolButton = button('tools',tools,'Wrench','icon');
  if (policy.disableTools) { toolButton.disabled = true; toolButton.title = t('managedPolicy'); }
  nav.append(toolButton,button('log',logViewer,'ScrollText','icon'));
  nav.append(button('settings',preferences,'Settings','icon','Ctrl+,'));
  $('#heading').replaceChildren(el('h3','grow',t('profiles')),button('exchange',exchange,'ArrowLeftRight','icon'),button('new',() => edit(),'Plus','icon','Ctrl+T'));
  filter.placeholder = t('filter');
  filter.setAttribute('aria-label', t('filter'));
  renderTree();
  const empty = $('#empty');
  empty.replaceChildren(el('h1','',t('quick')),el('div','row',...quickField()),button('new',() => edit(),'Plus','primary'));
  const recent = state.recent.map(id => state.profiles.find(p => p.id === id)).filter(Boolean);
  if (recent.length) empty.append(el('h3','',t('recent')));
  for (const p of recent) {
    const row = el('button','item',icon('History'),el('span','',p.name),el('small','',p.host));
    row.onclick = () => launch(p);
    empty.append(row);
  }
  renderTabs();
  if (policy.disableProfiles) {
    for (const control of document.querySelectorAll('#heading button,#actions button:not(:first-child),#empty .primary')) {
      control.disabled = true;
      control.title = t('managedPolicy');
    }
  }
}

function splitter(selector, key, min, max) {
  const handle = $(selector);
  handle.onpointerdown = event => handle.setPointerCapture(event.pointerId);
  handle.onpointermove = event => {
    if (!handle.hasPointerCapture(event.pointerId)) return;
    const requested = key === 'sidebar' ? event.clientX : innerWidth-event.clientX;
    const limit = innerWidth - (key === 'sidebar' ? $('#files') : side).offsetWidth - 210;
    const value = Math.max(min,Math.min(requested,max,limit));
    document.body.style.setProperty('--' + key, Math.round(value) + 'px');
  };
  handle.onlostpointercapture = async () => {
    await settings({ [key]:parseInt(document.body.style.getPropertyValue('--'+key)) });
    if (active?.status === 'connected') actions[active.recording ? 'stopRecording' : 'recordSession'] = recordSession;
  if (active?.filesOpen) showFiles(active);
  };
}

const defaults = {
  commands:'Ctrl+Shift+P',quick:'Ctrl+K',new:'Ctrl+T',closeTab:'Ctrl+W',
  nextTab:'Ctrl+Tab',previousTab:'Ctrl+Shift+Tab',profiles:'Ctrl+B',settings:'Ctrl+,',
  vertical:'Ctrl+Shift+D',horizontal:'Ctrl+Shift+E',copyText:'Ctrl+Shift+C',
  insert:'Ctrl+Shift+V',search:'Ctrl+Shift+F',files:'Ctrl+Shift+S',theme:'Ctrl+Shift+L'
};

function commands() {
  const actions = {
    commands:palette,quick:() => quick.focus(),profiles:toggleSide,theme:toggleTheme,
    settings:preferences,keys:keyManager,log:logViewer,bindings:editBindings
  };
  if (!policy.disableTools) actions.tools = tools;
  if (!policy.disablePowerShell) actions.elevate = () => call('elevate');
  if (!policy.disableProfiles) Object.assign(actions,{ new:() => edit(),exchange });
  if (active) Object.assign(actions,{
    closeTab:() => closeTab(active),nextTab:() => cycle(false),previousTab:() => cycle(true),
    vertical:() => split('vertical'),horizontal:() => split('horizontal'),single:() => split(''),
    copyText:() => shortcut('KeyC'),insert:() => shortcut('KeyV'),search:() => shortcut('KeyF'),
    saveBuffer,rename,copy:() => launch(active.profile)
  });
  if (active?.status === 'connected') actions[active.recording ? 'stopRecording' : 'recordSession'] = recordSession;
  if (active?.files && active.status === 'connected') actions.files = () => toggleFiles(active);
  if (selected && !selected.shared && !policy.disableProfiles) actions.edit = () => edit(selected);
  return actions;
}

function binding(event) {
  if (!event.ctrlKey || event.altKey || event.metaKey || !/^(Key[A-Z]|Tab|Comma)$/.test(event.code)) return '';
  return 'Ctrl+' + (event.shiftKey ? 'Shift+' : '') + event.code.replace('Key','').replace('Comma',',');
}

async function editBindings() {
  const current = { ...defaults,...state.bindings };
  const feedback = el('p','error');
  const fields = Object.keys(defaults).map(name => {
    const field = input(name,current[name]);
    field.readOnly = true;
    field.onkeydown = event => {
      const key = binding(event);
      if (!key) return;
      event.preventDefault();
      if (Object.values(current).includes(key) && current[name] !== key) {
        feedback.textContent = t('conflict');
        return;
      }
      feedback.textContent = '';
      current[name] = field.value = key;
    };
    return el('label','row binding',t(name),field);
  });
  await modal('bindings',[el('p','hint',t('shortcutHint')),feedback,...fields],
    [['cancel',''],['save','save','primary']],null,async () => {
      await settings({ bindings:current });
      return true;
    });
}

async function palette() {
  const search = input('commandSearch');
  const results = el('div','commands');
  const actions = commands();
  const keys = { ...defaults,...state.bindings };
  let execute;
  function draw() {
    results.replaceChildren();
    const query = search.value.toLowerCase().trim();
    function row(label,detail,action) {
      if (!(label + ' ' + detail).toLowerCase().includes(query)) return;
      const item = el('button','item',el('span','',label),el('small','',detail));
      item.type = 'button';
      item.onclick = () => { execute = action; item.closest('dialog').close(); };
      results.append(item);
    }
    for (const [key,run] of Object.entries(actions))
      if (key !== 'commands') row(t(key), keys[key] ?? '',run);
    for (const profile of state.profiles) row(profile.name,profile.host,() => launch(profile));
    if (!results.childElementCount) results.append(t('nothing'));
  }
  search.oninput = draw;
  search.onkeydown = event => {
    if (event.key === 'Enter') { event.preventDefault(); results.querySelector('button')?.click(); }
    if (event.key === 'ArrowDown') results.querySelector('button')?.focus();
  };
  draw();
  await modal('commands',[search,results],[['cancel','']],search);
  execute?.();
}

document.addEventListener('keydown', event => {
  if ($('dialog[open]')) return;
  if (event.key === 'Escape' && compact.matches && !event.target.closest('.terminal')) {
    side.hidden = true;
    hideFiles();
  }
  if (event.altKey && event.key.startsWith('Arrow') && switchPane()) { event.preventDefault(); event.stopPropagation(); return; }
  if (event.target.closest('.terminal') && !event.shiftKey) return;
  const key = binding(event);
  if (!key) return;
  const action = Object.entries({ ...defaults,...state.bindings }).find(([,value]) => value === key);
  if (!action) return;
  event.preventDefault();
  event.stopPropagation();
  commands()[action[0]]?.();
},true);
filter.oninput = renderTree;
compact.onchange = () => { side.hidden = $('#left').hidden = compact.matches; if (state) renderTabs(); };
compact.onchange();
splitter('#left','sidebar',200,420);
splitter('#right','files',240,800);
window.addEventListener('workspace',render);
window.addEventListener('activeTab',() => {
  selected = active?.profile;
  render();
});
await init();
restoreLayout();
document.body.hidden = false;
