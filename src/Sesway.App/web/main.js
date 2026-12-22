import { systemFiles } from './files.js';
import { available as canElevate,sudoButton,manageSudo } from './privileges.js';
import { tunnels,snippets } from './automation.js';
import { database,admin,securityCheck,guard,databasePorts } from './linux.js';
import { describe,launchWsl,wslFields } from './wsl.js';
import { dashboard,monitor,highlightOn,toggleHighlight,footerTools } from './resources.js';
import { logs } from './liveLogs.js';
import { library,compose } from './editor.js';
import { docker,kube } from './services.js';
import { securityPane, configure, lock } from './security.js';
import { tools } from './tools.js';
import { logViewer } from './journal.js';
import { keyManager } from './keys.js';
import { exchange } from './exchange.js';
import { ansible } from './ansible.js';
import { releaseNotice, updateToggle } from './release.js';
import { $, el, t, call, icon, logo, button, input, modal, confirmAction, notify, state, settings, update, post, init, date, system } from './ui.js';
import { environmentBadge,compactMode,glyph,tint,profileStyle,stylePicker,saveStyle,chooseStyle } from './appearance.js';
import { broadcast,detach,workspaces,gridView,sessions,home, active, openTab, restoreLayout, setSessionPolicy, renderTabs, split, switchPane, rename, saveBuffer, recordSession, closeTab, cycle, shortcut } from './sessions.js';
import { toggleFiles, showFiles } from './files.js';
import { vncTools } from './vnc.js';

const policy = await call('policy');
// On Linux and macOS the local profile opens the user's own shell; PowerShell is one option of it.
const localLabel = () => system.os === 'windows' ? 'localPS' : 'localShell';
setSessionPolicy(policy);
const build = await fetch('build.json').then(response => response.json());
const side = $('#side');
const tabStrip = $('#tabs');
const filter = $('#filter');
const compact = matchMedia('(max-width:768px)');
const collapsed = new Set();
let selected;
let quick;
let headerValue = '';

function launch(profile) {
  if ((profile.wsl && policy.disableWsl) || (profile.rdp && policy.disableRdp) || (profile.vnc && policy.disableVnc) ||
    (profile.powerShell && policy.disablePowerShell)) return notify('managedPolicy');
  if (compact.matches) side.hidden = true;
  notify();
  if (profile.rdp?.external) update('rdp',{ profile });
  else return openTab(profile);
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

async function edit(profile = {},preset = '') {
  if (policy.disableProfiles || profile.shared) return notify('managedPolicy');
  const fields = el('div','fields');
  const advanced = el('div','fields');
  const details = el('details','more',el('summary','',t('advanced')),advanced);
  const controls = {};
  const errors = {};
  const hints = { name:t('nameHint'), host:t('hostHint'), group:t('noFolder') };
  function add(parent, key, fallback = '', range = null, wide = false) {
    const value = profile[key] ?? fallback;
    const field = key === 'auth' ? select({ password:t('password'), key:t('key'), managed:t('managed'), agent:t('agent'), interactive:t('interactive') },value)
      : input(key,value,range ? 'number' : 'text');
    if (range) [field.min, field.max] = range;
    // The label already names the field; a placeholder only earns its place with an example.
    if (field.tagName === 'INPUT') field.placeholder = hints[key] || '';
    field.required = range != null || ['name','host','user'].includes(key);
    controls[key] = field;
    errors[key] = el('small','error');
    parent.append(el('label',wide ? 'wide' : '',t(key),field,errors[key]));
  }
  add(fields,'name');
  // The profile's icon sits in front of its name; a click opens the icon grid.
  let look = null;
  let protocolNow = null;
  // Until an icon is picked, the button shows the default icon of the chosen protocol and name.
  const draft = () => protocolNow ? { ...profile,name:controls.name.value,
    rdp:protocolNow === 'rdp' ? profile.rdp || {} : null,vnc:protocolNow === 'vnc' ? profile.vnc || {} : null,
    wsl:protocolNow === 'wsl' ? profile.wsl || {} : null,powerShell:protocolNow.endsWith('PS') ? profile.powerShell || {} : null } : profile;
  const lookButton = el('button','lookButton');
  const showLook = () => {
    const style = look || profileStyle(profile);
    const symbol = icon(glyph(draft(),style));
    symbol.style.color = tint(style);
    lookButton.replaceChildren(symbol);
  };
  lookButton.type = 'button';
  lookButton.title = t('profileIcon');
  lookButton.setAttribute('aria-label',t('profileIcon'));
  lookButton.onclick = async () => {
    const picker = stylePicker(draft(),look || profileStyle(profile));
    if (await modal('profileIcon',[picker.node],[['cancel',''],['ok','ok','primary']],picker.node.querySelector('input:checked')) === 'ok') {
      look = picker.value();
      showLook();
    }
  };
  showLook();
  controls.name.addEventListener('input',showLook);
  const nameRow = el('div','nameRow');
  controls.name.replaceWith(nameRow);
  nameRow.append(lookButton,controls.name);
  add(fields,'group');
  // Address and port share one row; the port only needs room for five digits.
  const endpoint = el('div','endpoint wide');
  add(endpoint,'host');
  add(endpoint,'port',22,[1,65535]);
  fields.append(endpoint);
  add(fields,'user');
  add(fields,'auth','password');
  const keys = await call('keys');
  const managed = select(Object.fromEntries(keys.map(k => [k.id,k.name + ' · ' + k.fingerprint.slice(7,18)])),profile.keyId ?? keys[0]?.id);
  const keyField = el('label','wide',t('managed'),managed);
  fields.append(keyField);
  const list = el('datalist');
  list.id = 'folders';
  for (const folder of state.folders) list.append(new Option(folder));
  controls.group.setAttribute('list','folders');
  fields.append(list);
  add(advanced,'environment');
  const keyPath = input('keyPath',profile.keyPath);
  keyPath.className = 'grow mono';
  const pathField = el('label','wide',t('keyPath'),el('div','row',keyPath,
    button('browse',async () => { keyPath.value = await call('pickKey'); },'FolderOpen')));
  const secretInfo = await call('security');
  const saved = secretInfo.saved.includes(profile.id);
  const password = input(saved ? 'keepSecret' : 'askLater','','password');
  const passwordLabel = el('span');
  const secretField = el('label','wide',passwordLabel,password);
  fields.append(pathField,secretField);
  controls.auth.onchange = () => {
    const ssh = kind.value === 'ssh';
    keyField.hidden = controls.auth.value !== 'managed' || !ssh;
    pathField.hidden = controls.auth.value !== 'key' || !ssh;
    secretField.hidden = policy.disablePasswordSaving || !ssh || !['password','key','managed'].includes(controls.auth.value);
    passwordLabel.textContent = t(ssh && controls.auth.value !== 'password' ? 'savePhrase' : 'savePassword');
  };
  add(advanced,'tags');
  add(advanced,'note','',null,true);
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
  const via = select({'':t('direct'),...Object.fromEntries(state.profiles.filter(p => p.id !== profile.id &&
    !p.legacy && !p.powerShell && !p.wsl && !p.rdp && !p.vnc).map(p => [p.id,p.name]))},profile.via || '');
  if (profile.via && !via.value) { via.add(new Option(t('gatewayMissing'),profile.via)); via.value = profile.via; }
  sshOptions.append(el('label','wide',t('bastion'),via));
  const sudo = select({auto:t('sudoAuto'),password:t('sudoSeparate'),ssh:t('sudoReuse'),nopass:t('sudoNoPassword'),off:t('sudoOff')},profile.sudo || 'auto');
  sudo.setAttribute('aria-label',t('sudoModeLabel'));
  const checkSudo = () => {
    sudo.disabled = legacy.checked || policy.disableTools;
    sudo.querySelector('[value=ssh]').disabled = controls.auth.value !== 'password';
    if (controls.auth.value !== 'password' && sudo.value === 'ssh') sudo.value = 'auto';
  };
  legacy.addEventListener('change',checkSudo);
  controls.auth.addEventListener('change',checkSudo);
  checkSudo();
  sshOptions.append(el('label','wide',t('sudoModeLabel'),sudo),el('small','hint wide',t('sudoProfileHint')));
  advanced.append(sshOptions);
  const ps = profile.powerShell;
  const linux = wslFields(profile.wsl);
  const protocol = preset || (profile.wsl ? 'wsl' : profile.rdp ? 'rdp' : profile.vnc ? 'vnc' : ps ? (ps.remote ? 'remotePS' : 'localPS') : 'ssh');
  const kind = select({ ssh:'SSH', rdp:'RDP', vnc:'VNC', localPS:t(localLabel()), wsl:'WSL', remotePS:t('remotePS') },protocol);
  if (!system.wsl && protocol !== 'wsl') kind.querySelector('option[value="wsl"]')?.remove();
  // WinRM remoting needs WSMan, which PowerShell on Linux and macOS lacks.
  if (system.os !== 'windows' && protocol !== 'remotePS') kind.querySelector('option[value="remotePS"]')?.remove();
  for (const option of kind.options) {
    option.disabled = option.value === 'wsl' ? policy.disableWsl : option.value === 'rdp' ? policy.disableRdp :
      option.value === 'vnc' ? policy.disableVnc : option.value.endsWith('PS') && policy.disablePowerShell;
    if (option.disabled) option.text += ' · ' + t('managedPolicy');
  }
  const shell = select(system.os === 'windows' ? { auto:t('auto'),pwsh:'pwsh.exe',powershell:'powershell.exe' }
    : { system:t('userShell'),pwsh:'pwsh' },ps?.shell || (system.os === 'windows' ? 'auto' : 'system'));
  const folder = input('folder',ps?.folder);
  const ssl = input('ssl','','checkbox');
  ssl.checked = ps?.ssl ?? true;
  const auth = select({ Default:'Default',Kerberos:'Kerberos',Negotiate:'Negotiate' },ps?.authentication || 'Default');
  const config = input('configuration',ps?.configuration);
  folder.placeholder = '';
  config.placeholder = t('optional');
  const remoting = el('div','fields wide',el('label','',t('authentication'),auth),
    el('label','',t('configuration'),config),el('label','row wide',ssl,t('ssl')));
  const shellForm = el('div','fields',el('label','',t('folder'),folder),el('label','',t('shell'),shell),remoting);
  ssl.onchange = () => { controls.port.value = ssl.checked ? 5986 : 5985; };
  const remote = el('div','fields');
  const options = {};
  const model = { domain:'',external:false,gateway:'',screen:'full',width:1280,height:800,clipboard:true,drives:false,admin:false,serverSignIn:false,...profile.rdp };
  for (const [name,value] of Object.entries(model)) {
    const checkbox = typeof value === 'boolean';
    const field = name === 'screen' ? select({ full:t('full'),window:t('window'),multi:t('multi') },value)
      : input(name,value,checkbox ? 'checkbox' : typeof value === 'number' ? 'number' : 'text');
    if (checkbox) field.checked = value;
    if (field.type === 'number') { field.min = 200; field.max = 8192; field.required = true; }
    if (field.type === 'text') field.placeholder = name === 'domain' || name === 'gateway' ? t('optional') : '';
    options[name] = field;
    const container = name === 'domain' ? fields : remote;
    container.append(checkbox ? el('label','row wide',field,t(name)) : el('label',name === 'gateway' ? 'wide' : '',t(name),field));
  }
  // VNC: how the screen fits the tab, picture quality, clipboard and an SSH route.
  const screenVnc = { scale:'fit',quality:'auto',clipboard:false,viewOnly:false,...profile.vnc };
  const vncScale = select({ fit:t('vncScaleFit'),resize:t('vncScaleResize'),none:t('vncScaleNone') },screenVnc.scale);
  const vncQuality = select({ auto:t('auto'),high:t('vncQualityHigh'),low:t('vncQualityLow') },screenVnc.quality);
  const vncClipboard = input('vncClipboard','','checkbox');
  vncClipboard.checked = !!screenVnc.clipboard;
  const vncViewOnly = input('vncViewOnly','','checkbox');
  vncViewOnly.checked = !!screenVnc.viewOnly;
  const vncOptions = el('div','fields wide',el('label','',t('vncScale'),vncScale),el('label','',t('vncQuality'),vncQuality),
    el('label','row wide',vncClipboard,t('vncClipboard')),el('label','row wide',vncViewOnly,t('vncViewOnly')));
  const vncVia = select({'':t('direct'),...Object.fromEntries(state.profiles.filter(p => p.id !== profile.id &&
    !p.legacy && !p.powerShell && !p.wsl && !p.rdp && !p.vnc).map(p => [p.id,p.name]))},profile.vnc ? profile.via || '' : '');
  if (profile.vnc && profile.via && !vncVia.value) { vncVia.add(new Option(t('gatewayMissing'),profile.via)); vncVia.value = profile.via; }
  const vncRoute = el('label','wide',t('vncVia'),vncVia,el('small','hint',t('vncViaHint')));
  advanced.append(vncOptions);
  function toggleProtocol() {
    protocolNow = kind.value;
    showLook();
    controls.auth.onchange();
    remote.hidden = options.domain.parentElement.hidden = kind.value !== 'rdp';
    options.screen.parentElement.hidden = !options.external.checked;
    options.serverSignIn.parentElement.hidden = options.external.checked;

    help.textContent = t(kind.value+'Help');
    linuxTip.hidden = kind.value !== 'rdp';
    for (const b of protocols.children) {
      b.classList.toggle('chosen',b.dataset.kind === kind.value);
      b.setAttribute('aria-pressed',b.dataset.kind === kind.value);
    }
    linux.toggle(kind.value === 'wsl');
    shellForm.hidden = !kind.value.endsWith('PS');
    remoting.hidden = kind.value !== 'remotePS';
    controls.user.parentElement.hidden = !shellForm.hidden || !linux.root.hidden;
    endpoint.hidden = controls.host.parentElement.hidden = controls.port.parentElement.hidden = kind.value === 'localPS' || !linux.root.hidden;
    controls.scrollback.parentElement.hidden = !remote.hidden || kind.value === 'vnc';
    sshOptions.hidden = kind.value !== 'ssh';
    vncOptions.hidden = vncRoute.hidden = kind.value !== 'vnc';
    // Most VNC servers ask only for a password.
    controls.user.required = kind.value !== 'vnc';
    controls.user.placeholder = kind.value === 'vnc' ? t('optional') : '';
    for (const key of ['auth','directory','keepAlive','timeout','startupCommand'])
      controls[key].parentElement.hidden = kind.value !== 'ssh';
  }
  kind.onchange = () => { password.value = ''; toggleProtocol(); controls.port.value = kind.value === 'remotePS' ? (ssl.checked ? 5986 : 5985) : kind.value === 'vnc' ? 5900 : remote.hidden ? 22 : 3389; };
  options.external.onchange = toggleProtocol;
  // Only Windows has the embedded client; elsewhere RDP always opens in the system's RDP app.
  if (!system.embeddedRdp) {
    options.external.checked = true;
    options.external.disabled = true;
    options.external.parentElement.title = t('rdpExternalOnly');
  }
  controls.auth.addEventListener('change',() => { password.value = ''; });
  password.autocomplete = 'new-password';
  const help = el('p','hint protocolHint');
  // Ubuntu's own remote desktop and xrdp need a step on the server that people rarely know.
  const linuxTip = el('details','hint linuxTip',el('summary','',t('rdpLinuxTip')),el('p','',t('rdpLinuxHelp')));
  const protocols = el('div','protocols');
  kind.hidden = true;
  for (const option of kind.options) {
    const b = button(option.value,() => { if (kind.value !== option.value) { kind.value = option.value; kind.onchange(); } },
      option.value === 'wsl' ? 'PanelTopDashed' : option.value === 'rdp' ? 'Monitor' : option.value === 'vnc' ? 'ScreenShare' :
        option.value === 'ssh' ? 'Terminal' : 'SquareTerminal');
    b.dataset.kind = option.value;
    b.disabled = option.disabled;
    protocols.append(b);
  }
  fields.insertBefore(options.domain.parentElement,secretField);
  fields.insertBefore(vncRoute,secretField);
  advanced.append(remote);
  if (preset) kind.onchange();
  else toggleProtocol();
  const generalError = el('p','error');
  const result = await modal(profile.id ? 'edit' : 'new',[kind,protocols,help,linuxTip,fields,shellForm,linux.root,details,generalError],
    [['cancel','','quiet'],['save','save','submit'],['saveConnect','launch','primary']],controls.name,async () => {
      const next = { ...profile,rdp:null,vnc:null,powerShell:null,wsl:null,keyId:null };
      next.keyPath = pathField.hidden ? '' : keyPath.value.trim();
      if (next.keyPath && !/^(?:[a-z]:[\\/]|\/(?!\/))/i.test(next.keyPath)) {
        generalError.textContent = t('keyMissing');
        keyPath.focus();
        return false;
      }
      next.via = !sshOptions.hidden ? via.value || null : !vncOptions.hidden ? vncVia.value || null : null;
      if (!vncOptions.hidden) next.vnc = { scale:vncScale.value,quality:vncQuality.value,clipboard:vncClipboard.checked,viewOnly:vncViewOnly.checked };
      next.retryAuto = !sshOptions.hidden && retry.checked;
      next.legacy = !sshOptions.hidden && legacy.checked;
      next.sudo = sshOptions.hidden ? 'auto' : next.legacy ? 'off' : sudo.value;
      next.terminalType = terminal.value;
      if (!keyField.hidden) {
        if (!managed.value) { errors.auth.textContent = t('keyAbsent'); return false; }
        next.keyId = managed.value;
      }

      if (!linux.root.hidden) {
        next.wsl = linux.value();
        if (!next.wsl) return false;
      }
      if (!shellForm.hidden) {
        next.powerShell = { shell:shell.value,folder:folder.value,remote:!remoting.hidden,
          ssl:ssl.checked,authentication:auth.value,configuration:config.value.trim() };

      }
      if (!remote.hidden) {
        next.rdp = {};
        for (const [name,field] of Object.entries(options)) {
          if (!field.validity.valid) { details.open = true; field.reportValidity(); return false; }
          next.rdp[name] = field.type === 'checkbox' ? field.checked :
            field.type === 'number' ? Number(field.value) : field.value.trim();
        }
      }
      let invalid;
      for (const [name,field] of Object.entries(controls)) {
        const value = name === 'auth' && kind.value !== 'ssh' ? 'password' :
          name === 'user' && next.wsl ? 'WSL' :
          name === 'startupCommand' && kind.value !== 'ssh' ? '' :
          name === 'user' && !shellForm.hidden ? 'PowerShell' :
          name === 'host' && (kind.value === 'localPS' || next.wsl) ? 'localhost' : field.value.trim();
        next[name] = field.type === 'number' ? Number(value) : value;
        const bad = !field.parentElement.hidden && !field.validity.valid || (field.required && !value) ||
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
        const savePassword = !secretField.hidden && password.value;
        if (savePassword && !(await call('security')).configured && !await configure()) return false;
        next.id ||= crypto.randomUUID();
        profile = { ...profile,id:next.id };
        filter.value = '';
        collapsed.delete(next.group);
        await update('save',{ profile:next });
        if (look) await saveStyle(next,look);
        selected = state.profiles.find(p => p.id === next.id);
        if (savePassword) await call('saveSecret',{ profileId:next.id,secret:password.value });
        return true;
      } catch (error) {
        const target = error === 'duplicateName' ? errors.name : generalError;
        target.textContent = t(error);
        return false;
      }
    });
  password.value = '';
  if (result) { renderTree(); if (result === 'launch') launch(selected); }
}

const protocol = p => p.wsl ? 'WSL' : p.rdp ? 'RDP' : p.vnc ? 'VNC' : p.powerShell ? p.powerShell.remote ? 'WinRM' : 'PS' : 'SSH';
function symbol(p) {
  const style = profileStyle(p);
  const node = icon(glyph(p,style));
  node.style.color = tint(style);
  return node;
}
const editable = p => !p.shared && !policy.disableProfiles;
const saveProfile = profile => update('save',{ profile });
let dragged;
let homeView = 'all';

// Terminal mouse handlers and blank areas can retain focus. Listen before
// a widget gets a chance to consume the pointer or keyboard event.
function dismissMenu(event) {
  const menu = $('.context');
  if (menu && !menu.contains(event.target)) menu.remove();
}
document.addEventListener('pointerdown',dismissMenu,true);
document.addEventListener('contextmenu',dismissMenu,true);
window.addEventListener('blur',() => $('.context')?.remove());
window.addEventListener('resize',() => $('.context')?.remove());
document.addEventListener('keydown',e => {
  if (e.key !== 'Escape') return;
  const menu = $('.context');
  if (!menu) return;
  e.preventDefault();
  e.stopImmediatePropagation();
  menu.remove();
  menu.anchor?.focus();
},true);

function context(event,items) {
  event.preventDefault();
  event.stopPropagation();
  $('.context')?.remove();
  const menu = el('div','context');
  menu.setAttribute('role','menu');
  const anchor = menu.anchor = event.currentTarget;
  for (const [label,action,glyph] of items) {
    const item = button(label,() => { menu.remove(); anchor.focus(); return action(); },glyph,label === 'remove' ? 'error' : '');
    item.setAttribute('role','menuitem');
    if (label === 'renameFile') item.append(el('kbd','', 'F2'));
    menu.append(item);
  }
  document.body.append(menu);
  const rect = anchor.getBoundingClientRect();
  menu.style.left = Math.max(4,Math.min(innerWidth-menu.offsetWidth-6,event.clientX || rect.left+10))+'px';
  menu.style.top = Math.max(4,Math.min(innerHeight-menu.offsetHeight-6,event.clientY || rect.bottom))+'px';
  menu.firstChild.focus();
  menu.onfocusout = e => { if (!menu.contains(e.relatedTarget)) menu.remove(); };
  menu.onkeydown = e => {
    if (e.key === 'Escape' || e.key === 'Tab') { e.preventDefault(); menu.remove(); anchor.focus(); }
    if (e.key === 'ArrowDown') (e.target.nextElementSibling || menu.firstChild).focus();
    if (e.key === 'ArrowUp') (e.target.previousElementSibling || menu.lastChild).focus();
  };
}

function attach(node,items) {
  node.oncontextmenu = e => context(e,items);
  node.onkeydown = e => {
    if (e.key === 'ContextMenu' || e.shiftKey && e.key === 'F10') return context(e,items);
    const label = { F2:'renameFile',Delete:'remove',Enter:e.altKey ? 'profileSettings' : 'connect' }[e.key];
    const match = items.find(i => i[0] === label);
    if (match) { e.preventDefault(); match[1](); }
  };
}

async function nameDialog(title,value,save) {
  const name = input('name',value);
  name.maxLength = 120;
  const error = el('small','error');
  const result = modal(title,[name,error],[['cancel',''],['save','yes','primary']],name,async () => {
    const text = name.value.trim();
    if (!text) { error.textContent = t('invalid'); return false; }
    try {
      if (text !== value) await save(text);
      return true;
    } catch (e) { error.textContent = t(e); return false; }
  });
  name.select();
  await result;
}

function folderDialog(before = '',prefix = '') {
  return nameDialog(before ? 'renameFile' : 'addFolder',before || prefix,async after => {
    filter.value = '';
    collapsed.delete(after);
    await update('folder',{ before,after });
  });
}

function profileItems(p) {
  const items = [['connect',() => launch(p),'Play']];
  if (editable(p)) items.push(
    ['profileSettings',() => edit(p),'Settings2'],
    ['renameFile',() => nameDialog('renameFile',p.name,name => saveProfile({ ...p,name })),'Pencil']);
  if (p.id) items.push(['profileIcon',() => chooseStyle(p),'Shapes']);
  if (editable(p)) items.push(
    ['move',async () => {
      const folder = select({},'');
      folder.add(new Option(t('ungrouped'),''));
      for (const name of state.folders) folder.add(new Option(name,name));
      folder.value = p.group;
      await modal('move',[folder],[['cancel',''],['save','yes','primary']],folder,async () => {
        collapsed.delete(folder.value);
        await saveProfile({ ...p,group:folder.value });
        return true;
      });
    },'FolderInput'],
    ['copy',() => edit({ ...p,id:undefined,name:p.name+' (2)' }),'Copy'],
    [p.favorite ? 'unfavorite' : 'favorite',() => saveProfile({ ...p,favorite:!p.favorite }),p.favorite ? 'StarOff' : 'Star'],
    ['remove',async () => {
      if (await confirmAction('remove',p.name,'remove')) await update('remove',{ profileId:p.id });
    },'Trash2']);
  return items;
}

function renderTree() {
  const query = filter.value.trim().toLowerCase();
  const tree = $('#tree');
  const groups = new Map();
  const branches = new Map();
  const folders = new Set([...state.folders,...state.profiles.map(p => p.group)].filter(Boolean));
  for (const path of [...folders]) {
    let parent = path;
    while (parent.lastIndexOf('/') > 0) { parent = parent.slice(0,parent.lastIndexOf('/')); folders.add(parent); }
  }
  for (const name of [...folders].sort((a,b) => a.split('/').length-b.split('/').length || a.localeCompare(b,state.language))) groups.set(name,[]);
  groups.set('',[]);
  const stars = [];
  for (const p of state.profiles.toSorted((a,b) => a.name.localeCompare(b.name,state.language))) {
    if (![p.name,p.user,p.host,p.tags,p.note,p.group,p.environment,protocol(p),describe(p)].some(text => text.toLowerCase().includes(query))) continue;
    if (p.favorite) stars.push(p);
    groups.get(p.group).push(p);
  }
  tree.replaceChildren();
  const rootItems = [['new',() => edit(),'Plus'],['addFolder',() => folderDialog(),'FolderPlus']];
  tree.oncontextmenu = e => { if (!policy.disableProfiles) context(e,rootItems); };
  function group(name,profiles) {
    const star = name === null;
    if (!profiles.length && (!name || query && !name.toLowerCase().includes(query))) return;
    const label = star ? t('favorite') : name?.split('/').at(-1) || t('ungrouped');
    const summary = el('summary','',icon('ChevronRight'),icon(star ? 'Star' : 'Folder'),el('span','cut grow',label),el('small','',profiles.length));
    const block = el('details','',summary);
    block.open = !!query || !collapsed.has(name);
    block.ontoggle = () => {
      if (!query && block.isConnected) block.open ? collapsed.delete(name) : collapsed.add(name);
    };
    if (!policy.disableProfiles && !star) {
      const items = [['new',() => edit({ group:name }),'Plus'],name ? ['addFolder',() => folderDialog('',name+'/'),'FolderPlus'] : rootItems[1]];
      if (name) items.push(['ansible',() => ansible({ folder:name,launch,policy }),'Workflow']);
      if (name && (state.folders.includes(name) || state.folders.some(f => f.startsWith(name+'/')))) items.push(
        ['renameFile',() => folderDialog(name),'Pencil'],
        ['remove',async () => {
          if (await confirmAction('remove',label+'\n'+t('removeFolder'),'remove')) await update('folder',{ before:name,after:'' });
        },'Trash2']);
      attach(summary,items);
      block.ondragover = e => { if (dragged) { e.preventDefault(); block.classList.add('drop'); } };
      block.ondragleave = () => block.classList.remove('drop');
      block.ondrop = e => {
        e.stopPropagation();
        e.preventDefault();
        block.classList.remove('drop');
        collapsed.delete(name);
        if (dragged && dragged.group !== name) saveProfile({ ...dragged,group:name });
      };
    }
    for (const profile of profiles) {
      const label = el('span','',profile.name);
      const start = profile.name.toLowerCase().indexOf(query);
      if (query && start >= 0) label.replaceChildren(profile.name.slice(0,start),
        el('mark','',profile.name.slice(start,start+query.length)),profile.name.slice(start+query.length));
      const row = el('button','item',symbol(profile),label);
      // SSH is the usual case and its icon says enough; only the other protocols are named.
      if (protocol(profile) !== 'SSH') row.append(el('small','',protocol(profile)));
      const marker = environmentBadge(profile);
      if (marker) row.append(marker);
      if (profile.shared) row.append(icon('LockKeyhole'));
      row.title = describe(profile)+' · '+t('treeHelp');
      row.classList.toggle('active',(selected?.id ?? active?.profile.id) === profile.id);
      row.onclick = () => {
        selected = profile;
        for (const item of tree.querySelectorAll('.item')) item.classList.toggle('active',item === row);
        actions();
      };
      row.ondblclick = () => launch(profile);
      attach(row,profileItems(profile));
      row.draggable = editable(profile);
      row.ondragstart = e => { dragged = profile; e.dataTransfer.setData('text/plain','Sesway'); };
      row.ondragend = () => { dragged = null; };
      block.append(row);
    }
    if (!profiles.length && !policy.disableProfiles)
      block.append(button('addHere',() => edit({ group:name }),'Plus','link'));
    const parent = name?.includes('/') ? branches.get(name.slice(0,name.lastIndexOf('/'))) : null;
    (parent || tree).append(block);
    if (name) branches.set(name,block);
  }
  group(null,stars);
  for (const [name,profiles] of groups) group(name,profiles);
  if (!tree.children.length) tree.append(el('p','hint',t(query ? 'nothing' : 'none')));
  actions();
}

function actions() {
  const p = selected;
  const bar = $('#actions');
  bar.replaceChildren();
  if (!p) return;
  bar.append(button('connect',() => launch(p),'Play','grow'));
  if (editable(p)) bar.append(button('profileSettings',() => edit(p),'Settings2','icon'),
    button('more',e => context(e,profileItems(p)),'Ellipsis','icon'));
}

function renderHome() {
  const empty = $('#empty');
  const title = el('div','row',el('h1','grow',t('connections')),button('new',() => edit(),'Plus','primary'));
  const launchers = el('div','launchers');
  const types = [['ssh','Terminal'],['rdp','Monitor'],['vnc','ScreenShare'],['localPS','SquareTerminal'],['wsl','PanelTopDashed']]
    .filter(([type]) => type !== 'wsl' || system.wsl);
  for (const [type,glyph] of types) {
    const label = type === 'localPS' ? localLabel() : type;
    const action = el('button','launcher',icon(glyph),el('span','',t(label)));
    action.title = t(label+'Short');
    action.dataset.kind = type;
    if (type === 'wsl') {
      action.disabled = policy.disableWsl;
      action.onclick = () => launchWsl(launch);
      const choose = button('wslChoose',() => launchWsl(launch,true),'ChevronDown','icon');
      choose.disabled = policy.disableWsl;
      launchers.append(el('div','wslLauncher',action,choose));
      continue;
    }
    action.disabled = type === 'localPS' ? policy.disablePowerShell : policy.disableProfiles || type === 'rdp' && policy.disableRdp || type === 'vnc' && policy.disableVnc;
    action.onclick = () => type === 'localPS'
      ? launch({ name:t(localLabel()),host:'localhost',user:system.os === 'windows' ? 'PowerShell' : 'shell',
        powerShell:system.os === 'windows' ? {} : { shell:'system' } }) : edit({},type);
    launchers.append(action);
  }
  const recent = state.recent.map(id => state.profiles.find(p => p.id === id)).filter(Boolean);
  const options = { all:state.profiles,recent,favorite:state.profiles.filter(p => p.favorite) };
  const tabs = el('div','homeTabs');
  for (const key of Object.keys(options)) {
    const b = button(key,() => { homeView = key; renderHome(); },null,
      key === homeView ? 'chosen' : '');
    tabs.append(b);
  }
  const list = el('div','homeList');
  // All servers are shown folder by folder, like the tree; recent ones keep their order.
  const matches = homeView === 'all' ? options.all.toSorted((a,b) => !a.group-!b.group || a.group.localeCompare(b.group,state.language) ||
    a.name.localeCompare(b.name,state.language)) : options[homeView];
  if (!matches.length) {
    list.append(el('section','welcome',el('h2','',t('empty'+homeView)),el('p','hint',t(homeView+'Hint'))));
    if (homeView === 'all' && !policy.disableProfiles) list.firstChild.append(button('exchange',exchange,'Import'));
  } else {
    let count = 0, cards, shown;
    const more = button('showMore',draw,'ChevronDown');
    function draw() {
      more.remove();
      for (const p of matches.slice(count,count+60)) {
        const section = homeView === 'all' ? p.group || t('ungrouped') : '';
        if (!cards || section !== shown) {
          if (section) list.append(el('h2','homeSection',section));
          list.append(cards = el('div','cards'));
          shown = section;
        }
        const info = el('div','grow',el('strong','cut',p.name),el('small','cut mono',describe(p)));
        const tile = el('span','tile',symbol(p));
        tile.dataset.kind = protocol(p);
        const card = el('div','hostCard',tile,info,environmentBadge(p) || '',
          button('connect',() => launch(p),'Play','icon go'),button('more',e => context(e,profileItems(p)),'Ellipsis','icon'));
        card.ondblclick = event => { if (!event.target.closest('button')) launch(p); };
        attach(card,profileItems(p));
        cards.append(card);
      }
      count += 60;
      if (count < matches.length) list.append(more);
    }
    draw();
  }
  empty.replaceChildren(title,el('div','homeBar',tabs,launchers),list);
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

const repository = 'https://github.com/InserT1k/sesway';

async function preferences(section = "general") {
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
    const pins = Object.entries(state.rdpCertificates || {});
    if (!Object.keys(state.hosts).length && !pins.length) hosts.append(el('p','hint',t('emptyHosts')));
    for (const [endpoint,sha256] of pins) {
      hosts.append(el('div','row',el('strong','grow cut','RDP · '+endpoint),button('remove',async () => {
        if (!await confirmAction('rdpForget',endpoint+'\nSHA-256\n'+sha256+'\n\n'+t('rdpForgetHint'),'remove')) return;
        try { await update('forgetRdp',{endpoint,sha256}); known(); }
        catch (error) { notify(error); }
      },'Trash2','icon')),el('pre','rdpDigest',sha256.match(/.{2}/g).join(' ')));
    }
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
  const theme = select({ dark:t('themeDark'),light:t('themeLight') },state.theme);
  theme.onchange = () => settings({ theme:theme.value });
  const pages = {
    general:el('div','stack',
      el('div','group',el('label','row',t('language'),language),el('label','row',t('themeLabel'),theme),el('label','row',t('darkTerminal'),dark)),
      el('div','group',el('div','row',el('span','grow',t('bindingsLabel')),button('edit',editBindings)),
        el('label','row',t('pasteProtection') + (pasteGuard.disabled ? ' · ' + t('managedPolicy') : ''),pasteGuard),updateToggle(policy))),
    vault:await securityPane(policy),
    known:el('div','stack',el('div','row',button('knownImport',async () => {
      if (!await confirmAction('knownImport',t('importWarning'),'import')) return;
      const before = Object.keys(state.hosts).length;
      await update('knownImport');
      known();
      hosts.prepend(el('p','accent',t('imported')+' · '+(Object.keys(state.hosts).length-before)));
    },'Import')),hosts),
    about:el('div','stack',el('p','','Sesway ' + build.version + ' · ' + t(build.signature)),
      el('p','','Copyright © 2026 Dmytro Kulish'),el('p','hint',t('licenseNotice')),
      el('div','row',el('code','grow cut',repository),button('copyLink',() => call('copy',{ text:repository }),'Copy','icon')),
      el('div','row',button('licenses',() => call('revealLicense').catch(notify),'Scale')),
      ...(system.offlineUpdate ? [el('h3','',t('offlineUpdate')),build.signature === 'signed' ? updateActions : el('p','hint',t('updateSigned'))] : []))
  };
  const menu = el('div','settingsNav');
  const panel = el('div','options settingsPanel');
  function show(key) {
    panel.replaceChildren(pages[key]);
    for (const b of menu.children) b.classList.toggle('chosen',b.dataset.page === key);
  }
  for (const key of Object.keys(pages)) {
    const b = button(key,() => show(key),{ general:'Settings2',vault:'KeyRound',known:'ShieldCheck',about:'Info' }[key]);
    b.dataset.page = key;
    menu.append(b);
  }
  show(section);
  await modal('settings',[el('div','settingsLayout',menu,panel)],[['close','']],menu.firstChild);

}

function toggleTheme() { return settings({ theme:state.theme === 'dark' ? 'light' : 'dark' }); }
function toggleSide() {
  if (innerWidth <= 1040 && active?.filesOpen) {
    toggleFiles(active);
    side.hidden = true;
  }
  side.hidden = !side.hidden;
  $('#left').hidden = side.hidden;
  if (!side.hidden) {

    filter.focus();
  }
}

// Labels hide only when the strip is too narrow: first on the less used tools, then on all of them.
// Tooltips and accessible names stay.
const toolsObserver = new ResizeObserver(() => fitTools());
function fitTools() {
  const strip = $('#sessionTools');
  if (strip.hidden) return;
  const overflow = () => strip.scrollWidth > strip.clientWidth + 1;
  strip.classList.remove('compactTools','iconsOnly');
  if (overflow()) strip.classList.add('compactTools');
  if (overflow()) strip.classList.add('iconsOnly');
}

function render() {
  toolsObserver.observe($('#sessionTools'));
  selected = state.profiles.find(p => p.id === selected?.id);
  const bar = $('#bar');
  const [field,go] = quickField();
  quick = field;
  field.value = headerValue;
  field.oninput = () => { headerValue = field.value; };
  const files = button('files',() => toggleFiles(active),'FolderOpen','keep','Ctrl+Shift+S');
  files.disabled = !active?.files || active.status !== 'connected';
  if (active && files.disabled) files.title = t('noFiles');
  const brand = el('div','brand',el('span','logo',logo()),el('strong','','Sesway'));
  // Beside open tabs the quick field folds into a round button and opens on focus.
  const address = el('div',active ? 'address folded' : 'address',icon('Zap'),field,el('kbd','','Ctrl K'),go);
  const controls = el('div','toolGroup',button('commands',palette,'Command','icon','Ctrl+Shift+P'),
    button('lock',lock,'LockKeyhole','icon','Ctrl+Shift+K'),button('theme',toggleTheme,state.theme === 'dark' ? 'Sun' : 'Moon','icon','Ctrl+Shift+L'),
    button('settings',() => preferences(),'Settings','icon','Ctrl+,'));
  bar.replaceChildren(brand,button('profiles',toggleSide,'PanelLeft','icon','Ctrl+B'),tabStrip,el('div','space'),address,controls);
  const strip = $('#sessionTools');
  // Buttons that do related work share one background.
  const group = (...items) => { if (items.length) strip.append(el('div','toolGroup',...items)); };
  // An embedded RDP desktop keeps the whole tab: its controls (key combinations the local system
  // keeps for itself, full screen) sit in the status line, not in a strip above the desktop.
  const remoteDesktop = active?.profile.rdp && !active.term && active.status === 'connected';
  const screenTools = active?.profile.vnc && active.status === 'connected' ? vncTools(active) : [];
  strip.hidden = !screenTools.length && (!active?.term || active.status !== 'connected');
  strip.replaceChildren();
  footerTools.replaceChildren();
  if (remoteDesktop) {
    const tab = active;
    if (system.remoteKeys) footerTools.append(button('remoteKeys',event => context(event,[
      ['ctrlAltDel','ctrlAltDel'],['ctrlShiftEsc','ctrlShiftEsc'],['win','win'],['altTab','altTab'],['printScreen','printScreen']
    ].map(([label,combination]) => [label,() => call('remoteKeys',{ id:tab.id,keys:combination }).catch(notify),'Keyboard'])),'Keyboard'));
    footerTools.append(button('fullScreen',focusMode,'Maximize2'));
  }
  // A desktop that closed leaves full screen, or nothing would show how to get out of it.
  if (document.body.classList.contains('focusMode') && !active?.term && !remoteDesktop) focusMode();
  const remoteFull = !!remoteDesktop && document.body.classList.contains('focusMode');
  document.body.classList.toggle('remoteFull',remoteFull);
  screenExit().hidden = !remoteFull;
  if (screenTools.length) strip.append(el('div','toolGroup',...screenTools));
  else if (!strip.hidden) {
    const tab = active;
    const linux = !tab.profile.powerShell && !policy.disableTools;
    const color = button('highlight',() => {
      toggleHighlight();
      color.classList.toggle('accent',highlightOn());
      color.setAttribute('aria-pressed',highlightOn());
    },'Highlighter','icon');
    color.classList.toggle('accent',highlightOn());
    color.setAttribute('aria-pressed',highlightOn());
    if (tab.files && tab.queue) files.append(tab.queue.badge);
    group(...(tab.files ? [files] : []),...(linux ? [
      button('resources',() => monitor(tab),'Activity','keep'),
      button('liveLogs',() => logs(tab,'systemd',{ action:'journal' }),'ScrollText','keep')] : []));
    group(...(!policy.disableTools && canElevate(tab.profile) ? [sudoButton(tab)] : []),...(linux ? [
      button('linuxAdmin',() => admin(tab),'ServerCog'),button('linuxAudit',() => securityCheck(tab),'ShieldCheck'),
      button('Docker',() => docker(tab),'Boxes'),button('Kubernetes',() => kube(tab),'Network')] : []));
    group(...(linux ? [
      button('snippets',() => snippets(tab),'NotebookTabs','icon'),
      ...(!tab.profile.wsl && !tab.profile.legacy ? [button('tunnels',() => tunnels(tab),'Cable','icon')] : []),
      button('library',() => library(tab),'BookOpen','icon')] : []));
    strip.append(el('span','grow'));
    group(button('compose',() => compose(tab),'CodeXml'),color,
      button('search',() => shortcut('KeyF'),'Search','icon','Ctrl+Shift+F'));
  }
  fitTools();
  if (active && !active.profile.id && !policy.disableProfiles) controls.prepend(button('save',() => edit(active.profile),'Save','icon'));
  for (const [op,symbol] of [['minimize','Minus'],['maximize','Square'],['quit','X']])
    bar.append(button(op === 'quit' ? 'close' : op,() => post({ op }),symbol,'icon caption'));

  const nav = $('nav');
  nav.replaceChildren(button('connections',home,'LayoutGrid'));
  if (!policy.disableTools) nav.append(button('dashboard',() => dashboard(sessions),'ChartNoAxesCombined'));
  nav.append(button('keys',keyManager,'KeyRound'));
  // Everything used now and then sits behind one button, with names instead of a column of icons.
  nav.append(button('moreTools',event => context(event,[
    ['workspaces',workspaces,'PanelsTopLeft'],
    ['vault',() => preferences('vault'),'ShieldCheck'],
    ...(policy.disableTools ? [] : [['tools',tools,'Wrench']]),
    ['log',logViewer,'ScrollText']
  ]),'Ellipsis'));
  $('#heading').replaceChildren(filter,button('new',() => edit(),'Plus','icon','Ctrl+T'),
    button('profileMenu',event => context(event,[['addFolder',() => folderDialog(),'FolderPlus'],['exchange',exchange,'ArrowLeftRight']]),'Ellipsis','icon'));
  filter.placeholder = t('filter');
  filter.setAttribute('aria-label', t('filter'));
  renderTree();
  if (!active) renderHome();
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
    if (active?.filesOpen) showFiles(active);
  };
}

const defaults = {
  commands:'Ctrl+Shift+P',quick:'Ctrl+K',new:'Ctrl+T',closeTab:'Ctrl+W',
  nextTab:'Ctrl+Tab',previousTab:'Ctrl+Shift+Tab',profiles:'Ctrl+B',settings:'Ctrl+,',
  vertical:'Ctrl+Shift+D',horizontal:'Ctrl+Shift+E',copyText:'Ctrl+Shift+C',
  insert:'Ctrl+Shift+V',search:'Ctrl+Shift+F',files:'Ctrl+Shift+S',theme:'Ctrl+Shift+L',broadcast:'Ctrl+Shift+A'
};

function commands() {
  const actions = {
    compactMode,workspaces,lock,commands:palette,quick:() => quick.focus(),profiles:toggleSide,theme:toggleTheme,
    settings:preferences,keys:keyManager,log:logViewer,bindings:editBindings
  };
  if (!policy.disableTools) Object.assign(actions,{tools,dashboard:() => dashboard(sessions)});
  if (!policy.disableWsl && system.wsl) Object.assign(actions,{ wsl:() => launchWsl(launch),wslChoose:() => launchWsl(launch,true) });
  if (!policy.disablePowerShell && system.elevate) actions.elevate = () => call('elevate');
  if (!policy.disableProfiles) Object.assign(actions,{ new:() => edit(),exchange });
  actions.ansible = () => ansible({ launch,policy });
  if (active) Object.assign(actions,{
    closeTab:() => closeTab(active),nextTab:() => cycle(false),previousTab:() => cycle(true),
    copy:() => launch(active.profile)
  });
  if (active?.term) Object.assign(actions,{
    gridView,focusMode,detach,broadcast,
    vertical:() => split('vertical'),horizontal:() => split('horizontal'),single:() => split(''),
    copyText:() => shortcut('KeyC'),insert:() => shortcut('KeyV'),search:() => shortcut('KeyF'),
    saveBuffer,rename
  });
  if (active?.term && active.status === 'connected') {
    if (!active.profile.powerShell && !policy.disableTools) actions.library = () => library(active);
    if (!policy.disableTools && canElevate(active.profile)) {
      actions.sudoManage = () => manageSudo(active);
      actions.sudoList = () => systemFiles(active);
    }
    actions.compose = () => compose(active);
    if (!active.profile.powerShell && !policy.disableTools) Object.assign(actions,{
      resources:() => monitor(active),liveLogs:() => logs(active,'systemd',{ action:'journal' }),
      databases:() => database(active),snippets:() => snippets(active),linuxAdmin:() => admin(active),linuxAudit:() => securityCheck(active),
      ...(!active.profile.wsl && !active.profile.legacy ? {tunnels:() => tunnels(active),databasePorts:() => databasePorts(active)} : {}),
      ...(!active.profile.wsl ? {harden:() => guard(active)} : {}),
      Docker:() => docker(active),Kubernetes:() => kube(active)
    });
  }
  if (active?.term && active.status === 'connected') actions[active.recording ? 'stopRecording' : 'recordSession'] = recordSession;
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
      if (key === 'Ctrl+Shift+K' || Object.values(current).includes(key) && current[name] !== key) {
        feedback.textContent = t('conflict');
        return;
      }
      feedback.textContent = '';
      current[name] = field.value = key;
    };
    return el('label','row binding',t(name),field);
  });
  await modal('bindings',[el('p','hint',t('shortcutHint')),feedback,el('div','bindingGrid',...fields)],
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
    for (const profile of state.profiles) row(profile.name,describe(profile),() => launch(profile));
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

// A remote desktop in full screen fills the whole monitor, so the way out is a thin handle at the
// top edge that opens into a button under the pointer (as in mstsc and MobaXterm). The RDP window
// covers the page, so placeRdp cuts the handle out of it like a menu; a resize event re-measures it.
// Made on first use: labels need the translations, which load after this module starts.
let exitHandle;
function screenExit() {
  if (!exitHandle) {
    exitHandle = el('div','screenExit',button('exitFullScreen',() => focusMode(),'Minimize2'));
    exitHandle.hidden = true;
    let closing;
    const show = open => {
      clearTimeout(closing);
      if (exitHandle.classList.contains('open') === open) return;
      exitHandle.classList.toggle('open',open);
      window.dispatchEvent(new Event('resize'));
    };
    exitHandle.onmouseenter = () => show(true);
    exitHandle.onmouseleave = () => { closing = setTimeout(() => show(false),700); };
    exitHandle.onfocusin = () => show(true);
    exitHandle.onfocusout = () => show(false);
    document.body.append(exitHandle);
  }
  return exitHandle;
}
const remoteScreen = () => active?.profile.rdp && !active.term && active.status === 'connected';
function focusMode() {
  const enabled = document.body.classList.toggle('focusMode');
  const remote = enabled && !!remoteScreen();
  document.body.classList.toggle('remoteFull',remote);
  post({op:'fullscreen',enabled});
  screenExit().hidden = !remote;
  screenExit().classList.remove('open');
  window.dispatchEvent(new Event('resize'));
}
document.addEventListener('keydown', event => {
  if (event.code === 'F11' && (active?.term || remoteScreen() || document.body.classList.contains('focusMode'))) {
    event.preventDefault();
    event.stopPropagation();
    focusMode();
    return;
  }
  if (event.ctrlKey && event.shiftKey && event.code === 'KeyK') {
    event.preventDefault();
    event.stopPropagation();
    lock();
    return;
  }
  if ($('dialog[open],.context')) return;
  if (event.key === 'Escape' && compact.matches && !event.target.closest('.terminal')) {
    side.hidden = true;
    if (active?.filesOpen) toggleFiles(active);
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
window.addEventListener('profileStyle',render);
window.addEventListener('activeTab',() => {
  if (!active?.term && !remoteScreen() && document.body.classList.contains('focusMode')) focusMode();
  selected = active?.profile;
  render();
});
await init();
restoreLayout();
document.body.hidden = false;
releaseNotice(policy,build.version);
