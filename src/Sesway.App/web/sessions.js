import { credentials } from './privileges.js';
import { autoRoutes } from './automation.js';
import { approveProduction } from './workbench.js';
import { environmentBadge,appearance,glyph,tint,stylePicker,saveStyle } from './appearance.js';
import { describe } from './wsl.js';
import { footer } from './resources.js';
import { highlight } from './highlight.js';
import { configure } from './security.js';
import { transfers } from './transfers.js';
import { $, el, t, button, input, icon, call, post, modal, confirmAction, notify, state, system, colors, preference, remember, date, update } from './ui.js';
import { showFiles, hideFiles, toggleFiles, refreshFiles } from './files.js';
import { startVnc, feedVnc, stopVnc, focusVnc } from './vnc.js';
import { bindBroadcast, toggleBroadcast, broadcasting, joined, mirror, forget, drawBar } from './broadcast.js';

const tabs = new Map();
let floating;
function dock() {
  if (!floating) return;
  const tab = floating;
  floating = null;
  clearInterval(tab.watch);
  tab.floating = null;
  if (tabs.has(tab.id)) {
    $('#panes').append(tab.pane);
    if (!active) activate(tab);
    else { renderTabs(); if (active === tab) tab.fit.fit(); }
  }
}
export async function detach() {
  if (floating) { floating.floating?.close(); dock(); return; }
  const tab = active;
  if (!tab?.term || await call('capturePrivacy')) return notify('privacyDetach');
  const popup = window.open('terminal.html','_blank','popup,width=900,height=600');
  if (!popup) return notify('failed');
  floating = tab;
  tab.floating = popup;
  const started = Date.now();
  tab.watch = setInterval(() => {
    if (popup.closed || !tabs.has(tab.id)) return dock();
    if (tab.pane.ownerDocument === popup.document) return;
    if (Date.now()-started > 12000) { popup.close(); dock(); notify('failed'); return; }
    if (!popup.document?.querySelector('#detached')) return;
    popup.document.title = 'Sesway · '+(tab.label || tab.profile.name);
    popup.document.body.style.cssText = document.body.style.cssText;
    popup.document.body.className = state.theme;
    popup.document.body.append(tab.pane);
    popup.addEventListener('pagehide',dock,{once:true});
    popup.addEventListener('keydown',e => {
      if (e.ctrlKey && e.shiftKey && e.code === 'KeyK') { e.preventDefault(); call('lock'); }
    });
    tab.pane.hidden = false;
    companion = null;
    activate(sessions().find(other => other !== tab));
    tab.fit.fit(); tab.term.focus();
  },150);
}
export const sessions = () => [...tabs.values()];
// Start or stop typing into several sessions, beginning with the terminals on screen.
export const broadcast = () => toggleBroadcast(sessions().filter(s => s.term && !s.pane.hidden));
bindBroadcast(sessions,() => renderTabs());
let grid = false;
export function gridView() {
  if (!active?.term || tabs.size < 2) return notify('splitHint');
  if (sessions().some(s => s.profile.rdp)) return notify('rdpSplit');
  grid = !grid;
  companion = null;
  orientation = '';
  renderTabs();
  persist();
}
export let sessionPolicy = {};
export function setSessionPolicy(policy) { sessionPolicy = policy; }
export let active;
let prompts = Promise.resolve();
let companion;
let orientation = '';
let ratio = 50;
let writing = Promise.resolve();
let grabbed;
const separator = el('div','splitter sessionDivider');
separator.tabIndex = 0;
separator.setAttribute('role','separator');
$('#panes').append(separator);
separator.hidden = true;

function persist() {
  const ids = new Set(state.profiles.map(p => p.id));
  const stored = [...tabs.values()].filter(tab => ids.has(tab.profile.id)).slice(0,20);
  const layout = {
    tabs:stored.map(tab => ({ profile:tab.profile.id,label:tab.label ?? '',...appearance(tab) })),
    active:stored.indexOf(active), companion:stored.indexOf(companion), direction:orientation,split:ratio,grid
  };
  writing = writing.then(() => call('layout',{ layout })).catch(notify);
}

export function restoreLayout() {
  const layout = state.layout;
  if (!layout?.tabs.length) return;
  const restored = layout.tabs.map(saved => {
    const profile = state.profiles.find(p => p.id === saved.profile);
    if (!profile || profile.rdp?.external) return null;
    const tab = openTab(profile,saved.label,false);
    if (saved.icon != null) tab.appearance = {icon:saved.icon,color:saved.color};
    return tab;
  });
  grid = !!layout.grid;
  orientation = layout.direction;
  ratio = layout.split;
  companion = restored[layout.companion];
  active = restored[layout.active] || restored.find(Boolean);
  if (active === companion) companion = null;
  renderTabs();
}

function resizeSplit(value, save = false) {
  ratio = Math.min(80,Math.max(20,Math.round(value)));
  $('#panes').style.setProperty('--pane-ratio',ratio+'%');
  separator.setAttribute('aria-valuenow',ratio);
  if (save) persist();
}

separator.onkeydown = event => {
  const delta = { ArrowLeft:-5,ArrowUp:-5,ArrowRight:5,ArrowDown:5 }[event.key];
  if (delta == null) return;
  event.preventDefault();
  resizeSplit(ratio+delta,true);
};
separator.onpointerdown = event => separator.setPointerCapture(event.pointerId);
separator.onpointermove = event => {
  if (!separator.hasPointerCapture(event.pointerId)) return;
  const rect = $('#panes').getBoundingClientRect();
  const value = orientation === 'vertical' ? (event.clientX-rect.left)/rect.width : (event.clientY-rect.top)/rect.height;
  resizeSplit(value*100);
};
separator.onlostpointercapture = persist;
export function split(direction) {
  if (direction && (active?.profile.rdp || [...tabs.values()].some(t => t.profile.rdp))) return notify('rdpSplit');
  if (direction && tabs.size < 2) return notify('splitHint');
  grid = false;
  orientation = direction;
  companion = direction ? [...tabs.values()].reverse().find(t => !t.floating && t !== active) : null;
  renderTabs();
  persist();
}

export function switchPane() {
  if (grid && innerWidth > 768) {
    const panes = sessions().filter(t => !t.pane.hidden);
    if (!panes.length) return false;
    activate(panes[(panes.indexOf(active)+1)%panes.length]);
    return true;
  }
  if (!companion || innerWidth <= 768) return false;
  activate(companion);
  return true;
}

export async function rename() {
  if (!active) return;
  const tab = active;
  const field = input('name',tab.label || tab.profile.name);
  field.maxLength = 120;
  const picker = stylePicker(tab.profile,appearance(tab));
  if (await modal('rename',[field,picker.node],[['cancel',''],['save','ok','primary']],field,() => !!field.value.trim())) {
    if (!tabs.has(tab.id)) return;
    tab.label = field.value.trim();
    tab.appearance = picker.value();
    await saveStyle(tab.profile,tab.appearance);
    renderTabs();
    persist();
  }
}

export async function recordSession() {
  const tab = active;
  if (!tab || tab.status !== 'connected') return;
  if (tab.recording) {
    await call('recordStop',{ id:tab.id });
    tab.recording = false;
  } else {
    const raw = input('rawOutput','','checkbox');
    const choice = await modal('recordSession',[el('p','warning',t('recordingWarning')),
      el('label','row',raw,t('rawOutput'))],[['cancel',''],['save','yes','primary']]);
    if (!choice || tab !== active || tab.status !== 'connected') return;
    await call('recordStart',{ id:tab.id,raw:raw.checked });
    tab.recording = tab.status === 'connected';
  }
  renderTabs();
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
  if (!state) return;
  if (!tab) return footer(null,t('ready')+'   ·   '+t('thisPC')+'   ·   '+t('profiles')+' '+state.profiles.length,sessionPolicy.disableTools);
  const seconds = Math.floor((Date.now() - tab.started) / 1000);
  const elapsed = [Math.floor(seconds/3600), Math.floor(seconds/60)%60, seconds%60]
    .map(n => String(n).padStart(2,'0')).join(':');
  const { profile, term } = tab;
  const parts = [t(tab.status), describe(profile,tab.distribution), tab.algorithms,
    tab.status === 'connected' && elapsed, term && term.cols + '×' + term.rows, term && 'UTF-8'];
  footer(tab,parts.filter(Boolean).join('   ·   '),sessionPolicy.disableTools);
}
setInterval(status, 1000);

let lastBounds = '';
let placing = 0;
function placeRdp() {
  if (!state) return;
  let rect;
  if (active?.profile.rdp && (active.status === 'connected' || (active.status === 'connecting' && active.showScreen)) &&
      !(innerWidth <= 768 && !$('#side').hidden)) {
    rect = active.screen.getBoundingClientRect();
  }
  // Menus and dialogs over the remote screen are cut out of it, so the screen stays visible around them.
  const holes = rect ? [...document.querySelectorAll('dialog[open],.context,.screenExit')].map(node => node.getBoundingClientRect())
    .filter(r => r.width && r.height && r.right > rect.left && r.left < rect.right && r.bottom > rect.top && r.top < rect.bottom)
    .slice(0,8).map(r => ({ x:Math.floor(r.x), y:Math.floor(r.y), width:Math.ceil(r.width)+1, height:Math.ceil(r.height)+1 })) : [];
  const area = { id:rect ? active.id : '', x:Math.round(rect?.x || 0), y:Math.round(rect?.y || 0),
    width:Math.round(rect?.width || 0), height:Math.round(rect?.height || 0), holes };
  const stamp = JSON.stringify(area);
  if (stamp === lastBounds) return;
  lastBounds = stamp;
  call('rdpBounds',area).catch(notify);
}
// Menus are placed after they are added, so measure on the next frame as well.
function queuePlace() {
  placeRdp();
  cancelAnimationFrame(placing);
  placing = requestAnimationFrame(placeRdp);
}
new MutationObserver(() => {
  if (active?.profile.rdp) queuePlace();
}).observe(document.body,{ childList:true,subtree:true,attributes:true,attributeFilter:['open','hidden','style'] });
window.addEventListener('resize',placeRdp);
// Keep the terminal mounted at its real size while connecting. The RDP HWND
// is shown on login or when the operator explicitly opens the sign-in screen.
function connectionPanel(tab) {
  const {profile:p, banner, status} = tab;
  const connecting = status === 'connecting';
  const restored = status === 'restored';
  const retry = !!tab.retryTimer;
  const details = tab.rdpFailure;
  const stamp = JSON.stringify([status,tab.rdpStage,tab.error,retry,tab.showScreen,
    tab.label,p.name,state.language,details]);
  if (banner.stamp === stamp) return;
  banner.stamp = stamp;
  const focused = banner.ownerDocument.activeElement;
  const focusInside = banner.contains(focused) || tab.screen.contains(focused);
  banner.hidden = status === 'connected';
  banner.replaceChildren();
  tab.screen.inert = !banner.hidden && !tab.showScreen;
  if (banner.hidden) return;

  const changeView = () => {
    clearTimeout(tab.revealTimer);
    tab.showScreen = !tab.showScreen;
    connectionPanel(tab);
    if (p.rdp) placeRdp();
  };
  const actions = el('div','connectionActions');
  const showSession = p.rdp && connecting && tab.rdpStage === 'rdpSigningIn';
  const showBuffer = tab.term && tab.everConnected && status === 'disconnected';
  if (connecting) {
    actions.append(button('cancel',() => closeTab(tab),'X'));
  } else {
    actions.append(button(restored ? 'resumeTab' : 'reconnect',() => connect(tab),
      restored ? 'Play' : 'RotateCw','primary'));
    if (p.rdp && details?.strict) {
      actions.append(button('rdpOnce',() => connect(tab,false,true),'KeyRound'));
    }
    if (!restored && p.rdp && !p.shared && !String(tab.error).startsWith('rdpPin')) {
      actions.append(button('rdpExternal',async () => {
        if (!await confirmAction('rdpExternal',describe(p),'connect')) return;
        try { await update('rdp',{profile:{...p,rdp:{...p.rdp,external:true}}}); }
        catch(e) { notify(e); }
      },'ExternalLink'));
    }
    if (retry) actions.append(button('stopRetry',() => {
      clearTimeout(tab.retryTimer);
      tab.retryTimer = null;
      renderTabs();
    },'X'));
  }
  if (showSession || showBuffer) {
    actions.append(button(tab.showScreen ? (p.rdp ? 'rdpHide' : 'connectionView') : showSession ? 'rdpView' : 'readTerminal',
      changeView,tab.showScreen ? (p.rdp ? 'EyeOff' : 'Info') : showSession ? 'Monitor' : 'Terminal'));
  }
  banner.classList.toggle('screenOpen',!!tab.showScreen);
  if (tab.showScreen) {
    // A slim strip above the remote screen: what is happening, where, and the two actions.
    actions.classList.add('compact');
    const endpoint = p.rdp || p.vnc ? (p.host.includes(':') ? '['+p.host+']' : p.host)+':'+p.port : describe(p,tab.distribution);
    const ended = ['disconnected','wslEnded','cancelled'].includes(tab.error);
    const note = el('span','stripText',t(connecting ? tab.rdpStage || 'connectingNow' :
      retry ? 'autoReconnect' : ended ? 'sessionClosed' : 'sessionFailed'));
    note.setAttribute('role','status');
    const strip = el('div','connectionStrip'+(connecting ? ' linking' : ''),el('span','stripPulse'),note,
      el('bdi','mono stripEndpoint',endpoint),actions);
    banner.append(strip);
  } else {
    const protocol = p.rdp ? 'RDP' : p.vnc ? (p.via ? 'VNC · SSH' : 'VNC') : p.wsl ? 'WSL' : p.powerShell ? 'PowerShell' : 'SSH';
    const endpoint = p.rdp || p.vnc ? (p.host.includes(':') ? '['+p.host+']' : p.host)+':'+p.port : describe(p,tab.distribution);
    const ended = ['disconnected','wslEnded','cancelled'].includes(tab.error);
    const failed = !connecting && !restored && !retry && !ended;
    const mode = connecting || retry ? 'linking' : restored ? 'standby' : failed ? 'failed' : 'ended';
    const route = el('div','connectionRoute',el('span','routeDevice',icon('Laptop')),
      el('span','routeTrack',el('i')),el('span','routeHub',icon(failed ? 'Unplug' : ended && !retry ? 'CircleStop' :
        p.rdp ? 'Monitor' : p.vnc ? 'ScreenShare' : p.powerShell ? 'SquareTerminal' : 'Terminal')),
      el('span','routeTrack',el('i')),el('span','routeDevice',icon(p.wsl || p.powerShell && !p.powerShell.remote ? 'AppWindow' : 'Server')));
    route.setAttribute('aria-hidden','true');
    const identity = el('div','connectionEndpoint',el('span','',protocol),el('bdi','mono',endpoint));
    const title = el('h2','',tab.label || p.name);
    const message = el('div','connectionMessage',t(connecting ? tab.rdpStage || 'connectingNow' :
      retry ? 'autoReconnect' : restored ? 'restored' : failed ? 'sessionFailed' : 'sessionClosed'));
    message.setAttribute('role','status');
    const content = el('div','connectionBody '+mode,route,title,identity,message);
    if (details && !connecting) {
      const code = details.reason < 0 ? '0x'+(details.reason >>> 0).toString(16).toUpperCase() : details.reason;
      const reason = details.certificate ? t('rdpCertificateRefused') : details.timeout ? t('rdpTimeout') :
        ['RDP '+code+' · '+details.extended,details.detail || t('rdpFailed'),details.serverSignIn && t('rdpServerSignInFailed'),
          [516,264].includes(details.reason) && t('rdpLinuxRefused'),details.reason === 2055 && t('rdpLinuxLogon')]
          .filter(Boolean).join('\n');
      content.append(el('div','connectionDetail rdpDetail',reason));
    } else if (!connecting && !restored && tab.error && tab.error !== 'disconnected') {
      content.append(el('div','connectionDetail',[t(tab.error),tab.vncReason].filter(Boolean).join('\n')));
    }
    content.append(actions);
    banner.append(content);
  }
  if (focusInside) {
    const button = [...actions.children].find(node => node.title === focused.title);
    (button || actions.firstChild).focus({preventScroll:true});
  }
}

export function renderTabs() {
  $('#tabs').replaceChildren();
  const tiled = grid && active?.term && innerWidth > 768 && tabs.size > 1;
  const visible = tiled ? sessions().filter(t => t.term && !t.floating && t !== active).slice(0,3) : [];
  const divided = !tiled && companion && innerWidth > 768;
  $('#panes').className = tiled ? 'quad' : divided ? orientation : '';
  separator.hidden = !divided;
  separator.setAttribute('aria-label',t('paneSize'));
  separator.setAttribute('aria-orientation',orientation === 'vertical' ? 'vertical' : 'horizontal');
  separator.setAttribute('aria-valuemin','20');
  separator.setAttribute('aria-valuemax','80');
  resizeSplit(ratio);
  if (divided && active) {
    active.pane.style.order = 0;
    separator.style.order = 1;
    companion.pane.style.order = 2;
  }
  $('#tabs').hidden = tabs.size === 0;
  $('#empty').hidden = !!active;
  $('#panes').hidden = !active;
  if (tabs.size) $('#tabs').append(button('connections',home,'House','icon'));
  if (sessions().filter(s => s.term).length > 1) {
    const share = button('broadcast',broadcast,'RadioTower','icon broadcastToggle','Ctrl+Shift+A');
    share.setAttribute('aria-pressed',broadcasting());
    $('#tabs').append(share);
  }
  for (const tab of tabs.values()) {
    const current = tab === active;
    const name = tab.label || tab.profile.name;
    const select = button(name, () => tab.floating ? tab.floating.focus() : activate(tab), null, '');
    const style = appearance(tab);
    const symbol = icon(glyph(tab.profile,style));
    symbol.style.color = tint(style);
    select.replaceChildren(symbol, el('span','cut',name), stateMark(tab.status));
    select.title = name + ' · ' + t(tab.status) + (tab.recording ? ' · ' + t('recording') : '');
    select.setAttribute('aria-label', select.title);
    select.dataset.state = tab.status;
    const marker = environmentBadge(tab.profile);
    if (marker) select.append(marker);
    if (tab.recording) {
      const dot = el('span','recDot');
      dot.title = t('recording');
      select.append(dot);
    }
    if (joined(tab)) select.append(el('span','broadcastMark',icon('RadioTower')));
    const group = el('div', current ? 'tab active' : 'tab', select,
      button('close', () => closeTab(tab), 'X', 'icon','Ctrl+W'));
    if (tab.recording) group.append(button('stopRecording', async () => {
      await call('recordStop',{ id:tab.id });
      tab.recording = false;
      renderTabs();
    },'Square','icon'));
    select.oncontextmenu = event => { event.preventDefault(); activate(tab); if (!tab.floating) rename(); };
    group.draggable = true;
    group.ondragstart = event => {
      grabbed = tab;
      event.dataTransfer.setData('text/plain','Sesway tab');
      event.dataTransfer.effectAllowed = 'move';
    };
    group.ondragend = () => { grabbed = null; };
    $('#tabs').append(group);
    if (current) group.scrollIntoView({ block:'nearest', inline:'nearest' });
    if (tiled) tab.pane.style.order = 0;
    tab.pane.hidden = !tab.floating && !current && !visible.includes(tab) && !(divided && tab === companion);
    tab.pane.classList.toggle('current',current);
    tab.pane.classList.toggle('broadcasting',joined(tab));
    if (tab.term) {
      const look = tab.term.options.theme = theme();
      tab.pane.classList.toggle('darkPane',state.darkTerminal && state.theme === 'light');
      tab.pane.style.setProperty('--terminal',look.background);
    }
    connectionPanel(tab);
  }
  drawBar();
  placeRdp();
  status();
}

// One small mark per state instead of a word, so tabs stay narrow. The word is in the tooltip and status line.
const marks = { connected:'stateOn', connecting:'stateBusy', disconnected:'stateOff', restored:'stateIdle' };
function stateMark(status) {
  const mark = el('span','stateMark '+(marks[status] || 'stateIdle'));
  if (status === 'connecting') mark.append(icon('LoaderCircle'));
  else if (status === 'disconnected') mark.append(icon('Unplug'));
  mark.setAttribute('aria-hidden','true');
  return mark;
}

window.addEventListener('profileStyle',({ detail }) => {
  for (const tab of tabs.values()) if (tab.profile.id === detail.id) tab.appearance = detail.style;
  if (tabs.size) { renderTabs(); persist(); }
});

export function home() {
  companion = null;
  activate(null,false);
  if (innerWidth <= 768) $('#side').hidden = true;
}

function activate(tab, save = true) {
  if (tab?.floating) { tab.floating.focus(); return; }
  if (tab && tab === companion) companion = active;
  if (tab?.profile.rdp) { grid = false; companion = null; }
  active = tab;
  hideFiles();
  renderTabs();
  if (tab) {
    tab.fit?.fit();
    if (tab.banner.hidden) { tab.term?.focus(); focusVnc(tab); }
    else tab.banner.querySelector('button')?.focus({preventScroll:true});
    if (tab.filesOpen) showFiles(tab);
  }
  window.dispatchEvent(new Event('activeTab'));
  if (save) persist();
}

export async function closeTab(tab) {
  if (!tab) return;
  if (tab.status === 'connected' && !await confirmClose(tab)) return;
  if (companion === tab || active === tab) companion = null;
  clearTimeout(tab.revealTimer);
  tabs.delete(tab.id);
  forget(tab);
  if (floating === tab) { tab.floating.close(); dock(); }
  clearTimeout(tab.retryTimer);
  tab.queue?.dispose();
  tab.observer.disconnect();
  if (tab.profile.vnc) stopVnc(tab);
  tab.cleanHighlight?.();
  tab.term?.dispose();
  tab.pane.remove();
  if (active === tab) activate([...tabs.values()].at(-1));
  else { renderTabs(); persist(); }
  await call('close', { id:tab.id });
}

// Shows what is being closed: the session, where it goes, how long it ran, and any file transfers it would stop.
async function confirmClose(tab) {
  const style = appearance(tab);
  const badge = el('span','closeGlyph',icon(glyph(tab.profile,style)));
  badge.style.color = tint(style);
  const minutes = Math.max(1,Math.round((Date.now() - tab.started) / 60000));
  const time = minutes < 60 ? minutes + ' ' + t('minutesShort') : Math.floor(minutes/60) + ' ' + t('hoursShort') + ' ' + minutes%60 + ' ' + t('minutesShort');
  const head = el('div','closeCard',badge,
    el('div','grow',el('strong','cut',tab.label || tab.profile.name),
      el('small','cut mono',describe(tab.profile,tab.distribution)),
      el('small','closeMeta',el('span','stateMark stateOn'),t('connected')+' · '+time)));
  const content = [head];
  const moving = tab.queue?.active() || 0;
  if (moving) content.push(el('p','closeWarn',icon('ArrowDownUp'),t('closeTransfers').replace('{0}',moving)));
  return await modal('closeOne',content,[['cancel','','quiet'],['closeSession','yes','danger']]) === 'yes';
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

async function trustRdp({endpoint,certificate:c,pin}) {
  const digest = hash => el('pre','rdpDigest',hash.match(/.{2}/g).join(' '));
  const body = [el('strong','mono',endpoint)];
  if (pin) body.push(el('p','warning',t('rdpPinChanged')),el('strong','',t('previous')),digest(pin));
  const identity = el('div','rdpIdentity');
  for (const [label,value] of [['rdpCertName',c.name],['rdpIssuer',c.issuer],['rdpValid',date(c.notBefore)+' – '+date(c.notAfter)]])
    identity.append(el('span','hint',t(label)),el('bdi','',value || '—'));
  body.push(identity);
  if (!c.current) body.push(el('p','warning',t('rdpPinExpired')));
  if (c.nameMismatch) body.push(el('p','warning',t('rdpMismatch')));
  if (c.chainError) body.push(el('p','warning',t('rdpUnknownCa')));
  body.push(el('strong','',t('rdpFingerprint')+' · SHA-256'),digest(c.sha256));
  if (pin) return modal('rdpChanged',body,[['close','']]);
  body.push(el('p','hint',t('verify')+' '+t('rdpScope')));
  const actions = [['cancel',''],['once','once']];
  if (c.current) actions.push(['rdpTrust','save','primary']);
  return modal('rdpCertificate',body,actions);
}

async function prompt(tab, kind, data) {
  if (kind === 'rdpCertificate') return trustRdp(data);
  if (kind === 'sudoPassword') return credentials(tab,data);
  if (kind === 'rememberPath') return await confirmAction(kind,data,'save') ? 'yes' : '';
  if (kind === 'trust') return trust(data);
  if (kind === 'authorizeSecret') return await confirmAction(kind,describe(tab.profile)+'\n'+data.sha256+
    '\n\n'+t('bindSecretHint'),'connect') ? 'yes' : '';
  if (kind === 'keyCommand') return await confirmAction('installKey',
    [data.server,data.fingerprint,t(kind),data.command].join('\n\n'),'installKey') ? 'yes' : '';
  if (kind === 'startupReview') return await confirmAction(kind,data,'run') ? 'yes' : '';
  const field = input(kind, '', 'password');
  const label = describe(tab.profile,tab.distribution);
  const body = [el('strong','mono',label)];
  if (kind === 'challenge') body.push(el('pre','',data));
  if (kind === 'passphrase' && data?.retry) body.push(el('p','error',t('passphraseRetry')));
  body.push(field);
  const save = input('rememberSecret','','checkbox');
  const canSave = tab.profile.id && !tab.profile.shared && kind !== 'challenge' && !sessionPolicy.disablePasswordSaving
    && (!tab.profile.rdp || data?.canSave);
  if (tab.profile.rdp) {
    if (data.pinned) body.push(el('p','accent',t('rdpVerified')));
    if (data.unavailable) body.push(el('p','warning',t('rdpUnavailable')));
    if (data.switched) body.push(el('p','warning',t('rdpNlaSwitched')));
    body.push(el('p','hint',t(canSave ? 'rdpSaveHint' : 'rdpOnceHint')));
  }
  // RDP only: skip this dialog from now on and type the password on the server's own sign-in screen.
  // Not offered when the server accepts only NLA: it has no sign-in screen to type it on.
  const onServer = input('rdpServerSignInAsk','','checkbox');
  if (tab.profile.rdp && tab.profile.id && !tab.profile.shared && !data?.nla) {
    body.push(el('label','row',onServer,t('rdpServerSignInAsk')));
    onServer.onchange = () => {
      field.disabled = onServer.checked;
      save.disabled = onServer.checked;
      if (onServer.checked) save.checked = false;
    };
  }
  if (canSave) {
    body.push(el('label','row',save,t('rememberSecret')));
    save.onchange = async () => {
      if (save.checked && !(await call('security')).configured) save.checked = !!await configure();
    };
  }
  const result = await modal(kind,body,[['cancel',''],['connect','submit','primary']],field,() => true);
  const value = !result ? '' : onServer.checked ? '@' : (save.checked ? '+' : ':') + field.value;
  field.value = '';
  return value;
}

window.addEventListener('session', event => {
  const { id, kind, key, data } = event.detail;
  const tab = tabs.get(id);
  const reply = (value = '') => post({ op:'reply',key,value });
  if (kind === 'dock') return dock();
  if (kind === 'secretFailed') return notify(kind);
  if (kind === 'rdpTrusted' || kind === 'profilesChanged') return update('load').catch(notify);
  if (!tab) return;
  switch (kind) {
    case 'rdpStage':
      tab.rdpStage = data;
      clearTimeout(tab.revealTimer);
      if (data === 'rdpSigningIn') {
        // Interactive logon or a server banner can precede OnLoginComplete.
        tab.revealTimer = setTimeout(() => {
          if (tab.status !== 'connecting' || !tabs.has(id)) return;
          tab.showScreen = true;
          renderTabs();
        },2500);
      }
      renderTabs();
      break;
    case 'rdpFailure':
      tab.rdpFailure = data;
      break;
    case 'sudoStatus':
      tab.sudoUntil = data ? Date.now()+data*1000 : 0;
      if (!data) tab.sudoPrompt?.close();
      window.dispatchEvent(new Event('workspace'));
      break;
    case 'sudoEnd':
      tab.sudoPrompt?.close();
      break;
    case 'keyPath':
      tab.profile = { ...tab.profile,keyPath:data };
      update('load');
      break;
    case 'drop': if (tab.filesOpen && tab === active) tab.queue?.dropped(data); break;
    case 'connected':
      clearTimeout(tab.revealTimer);
      tab.algorithms = data.algorithms;
      tab.distribution = data.distribution;
      tab.started = Date.now();
      tab.everConnected = true;
      tab.status = kind;
      tab.files = data.files;
      if (!sessionPolicy.disableTools) autoRoutes(tab);
      if (tab.profile.vnc) startVnc(tab);
      if (tab.files) tab.queue ??= transfers(tab,() => refreshFiles(tab));
      renderTabs();
      if (tab.term) resize(tab);
      if (active === tab) tab.term?.focus();
      // A command prepared for this tab (Ansible) is typed once, when the shell is ready.
      if (tab.startup) { call('input',{ id,text:tab.startup }); delete tab.startup; }
      update('load');
      break;
    case 'vncData':
      feedVnc(tab,data);
      reply();
      break;
    case 'output':
      tab.term.write(Uint8Array.from(atob(data), c => c.charCodeAt(0)), reply);
      break;
    case 'recordFailed':
      tab.recording = false;
      notify(kind);
      renderTabs();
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

async function connect(tab, auto = false, once = false) {
  clearTimeout(tab.retryTimer);
  tab.retryTimer = null;
  if (!auto) tab.retries = 0;
  if (['restored','disconnected'].includes(tab.status) && tab.profile.id) {
    const updated = state.profiles.find(p => p.id === tab.profile.id);
    if (updated && !!updated.rdp === !!tab.profile.rdp && !!updated.vnc === !!tab.profile.vnc && !updated.rdp?.external) tab.profile = updated;
  }
  if (tab.pendingConnect || ['connecting','connected'].includes(tab.status)) return;
  tab.pendingConnect = true;
  try {
    if (tab.profile.legacy && sessionPolicy.disableLegacy) return notify('managedPolicy');
    if (tab.profile.legacy && !await confirmAction('legacySession',tab.profile.name,'connect')) return;
    if (!tabs.has(tab.id)) return;
    await start(tab,auto,once);
  } finally { tab.pendingConnect = false; renderTabs(); }
}

async function start(tab,auto,once) {
  const previousError = tab.error;
  tab.error = null;
  tab.showScreen = false;
  tab.rdpStage = '';
  tab.rdpFailure = null;
  tab.vncError = tab.vncReason = '';
  tab.isRoot = false;
  tab.sudoUntil = 0;
  delete tab.audit;
  tab.metrics = tab.lastPoll = null;
  tab.metricsError = '';
  tab.samples = [];
  const source = JSON.stringify(tab.profile);
  if (tab.queueProfile !== source) { tab.queue?.dispose(); tab.queue = null; }
  tab.queueProfile = source;
  tab.status = 'connecting';
  tab.files = false;
  tab.filesOpen = false;
  tab.algorithms = '';
  tab.distribution = '';
  tab.path = tab.profile.directory || '.';
  tab.entries = null;
  tab.cwd = '';
  if (previousError) tab.term?.writeln('');
  else tab.term?.reset();
  if (auto && active !== tab) renderTabs();
  else activate(tab);
  const { cols, rows } = tab.term || {};
  // The remote desktop opens at the size of this tab in physical pixels, without margins.
  const area = tab.profile.rdp ? tab.screen.getBoundingClientRect() : null;
  const pixels = area && { width:Math.round(area.width*devicePixelRatio), height:Math.round(area.height*devicePixelRatio) };
  try {
    // A VNC profile through SSH opens its gateway with a terminal size the server never shows.
    const size = tab.profile.vnc ? { cols:80, rows:24 } : { cols, rows };
    await call(tab.profile.rdp ? 'rdp' : tab.profile.vnc ? 'vnc' : 'connect', { id:tab.id, profile:tab.profile, ...size, once, ...pixels });
    tab.error = tab.profile.wsl ? 'wslEnded' : 'disconnected';
  } catch (error) { tab.error = error; }
  if (tab.profile.vnc) {
    stopVnc(tab);
    if (tab.vncError && tab.vncError !== 'disconnected') tab.error = tab.vncError;
  }
  clearTimeout(tab.revealTimer);
  if (!tabs.has(tab.id)) return;
  tab.sudoPrompt?.close();
  tab.sudoUntil = 0;
  tab.showScreen = false;
  tab.status = 'disconnected';
  tab.recording = false;
  tab.files = false;
  window.dispatchEvent(new Event('activeTab'));
  tab.filesOpen = false;
  if (active === tab) hideFiles();
  if (!tab.profile.rdp && tab.profile.retryAuto && !tab.profile.powerShell && !tab.profile.wsl && tab.everConnected && tab.retries < 3 &&
      ['disconnected','connectionError','timeoutError','refused','unreachable'].includes(tab.error)) {
    tab.retries++;
    tab.retryTimer = setTimeout(() => connect(tab,true), 2000 * 2 ** (tab.retries-1));
  }
  renderTabs();
}

function resize({ id, status, term }) {
  if (status === 'connected') call('resize',{ id, cols:term.cols, rows:term.rows });
}

export async function paste(tab, text) {
  if (tab.status !== 'connected' || !text) return;
  if (/[\r\n]/.test(text)) {
    try { await approveProduction(tab); } catch { return; }
  }
  if (text.length > 200000) return notify('invalid');
  if ((state.pasteProtection || sessionPolicy.forcePasteConfirmation) && /[\x00-\x1f\x7f-\x9f]/.test(text)) {
    const preview = text.replace(/[\x00-\x1f\x7f-\x9f]/g, c => '⟨' + c.charCodeAt(0).toString(16) + '⟩' + (c === '\n' ? '\n' : ''));
    if (!await confirmAction('paste',preview,'insert')) return;
  }
  if (active === tab || floating === tab) {
    tab.typed = performance.now();
    tab.term.paste(text);
  }
}

// A short note over the terminal that goes away by itself; works in the detached window too.
function hint(tab, key) {
  tab.pane.querySelector('.terminalToast')?.remove();
  const note = el('div','terminalToast',t(key));
  note.setAttribute('role','status');
  tab.pane.append(note);
  setTimeout(() => note.remove(),key === 'copied' ? 1200 : 5000);
}

// Copies the selected text. False when nothing is selected, so the key or click keeps its usual job.
function copySelection(tab, clear) {
  const text = tab.term.getSelection();
  if (!text) return false;
  call('copy',{ text }).then(() => {
    // Without the selection the next Ctrl+C interrupts and the next right click pastes.
    if (clear && tab.term.getSelection() === text) tab.term.clearSelection();
    hint(tab,'copied');
  },() => notify('copyFailed'));
  return true;
}
const pasteClipboard = async tab => paste(tab,await call('clipboard'));

export async function search(tab) {
  const query = input('search');
  query.maxLength = 160;
  const match = input('case','','checkbox');
  const regex = input('regex','','checkbox');
  const result = el('p');
  function find(backward = false) {
    const options = { caseSensitive:match.checked,regex:regex.checked };
    try {
      if (options.regex) new RegExp(query.value);
      const found = query.value && (backward ? tab.search.findPrevious(query.value,options) :
        tab.search.findNext(query.value,options));
      result.textContent = found ? '' : t('nothing');
    } catch { result.textContent = t('invalid'); }
    return false;
  }
  await modal('search',[query,el('label','row',match,t('case')),el('label','row',regex,t('regex')),result,
    button('previousMatch',() => find(true),'ArrowLeft')],
    [['close',''],['next','next','primary']],query,() => find());
  tab.term?.focus();
}

export function openTab(profile, label = "", now = true) {
  if (profile.rdp || profile.vnc) {
    const id = crypto.randomUUID();
    const screen = el('div',profile.vnc ? 'remoteDesktop vncScreen' : 'remoteDesktop');
    const banner = el('div','connectionPanel');
    const pane = el('div','pane',banner,screen);
    // noVNC follows the size of its own element; the RDP window is placed by the host.
    const observer = new ResizeObserver(profile.vnc ? () => {} : placeRdp);
    const tab = { id,profile,label,pane,banner,screen,observer,started:Date.now(),status:'restored' };
    tabs.set(id,tab);
    $('#panes').append(pane);
    observer.observe(screen);
    if (now) connect(tab);
    return tab;
  }
  const term = new Terminal({
    theme:theme(), fontFamily:'"Cascadia Mono", Consolas, monospace', fontSize:13,
    scrollback:profile.scrollback ?? 10000, allowProposedApi:true,
    linkHandler: { activate() {}, allowNonHttpProtocols:false },
    // Option+drag on a Mac selects while a program such as vim or tmux reads the mouse (Shift+drag elsewhere).
    macOptionClickForcesSelection:true, rightClickSelectsWord:false
  });
  // Never delegate clipboard reads or writes to terminal escape sequences.
  term.parser.registerOscHandler(52,() => true);
  const fit = new FitAddon.FitAddon();
  const finder = new SearchAddon.SearchAddon();
  term.loadAddon(fit);
  term.loadAddon(finder);
  const screen = el('div','terminal');
  const banner = el('div','connectionPanel');
  const pane = el('div','pane',banner,screen);
  $('#panes').append(pane);
  $('#empty').hidden = true;
  term.open(screen);
  const id = crypto.randomUUID();
  const tab = { id, term, fit, search:finder, profile, pane, banner, screen, label,started:Date.now(),status:'restored' };
  pane.ondragover = event => { if (grabbed && orientation) event.preventDefault(); };
  pane.ondrop = event => {
    event.preventDefault();
    if (!grabbed || !orientation || grabbed === tab) return;
    if (tab.profile.rdp || grabbed.profile.rdp) return;
    active = tab;
    companion = grabbed;
    grabbed = null;
    renderTabs();
    persist();
  };
  tabs.set(id,tab);
  screen.addEventListener('focusin', () => {
    if (active !== tab && (companion === tab || grid && !tab.pane.hidden)) activate(tab);
  });
  tab.observer = new ResizeObserver(() => { if (screen.clientWidth && screen.clientHeight) fit.fit(); });
  tab.observer.observe(screen);
  term.onResize(() => resize(tab));
  term.parser.registerOscHandler(7,value => {
    try {
      const url = new URL(value);
      const path = decodeURIComponent(url.pathname);
      if (url.protocol === 'file:' && path.startsWith('/') && !/[\x00-\x1f\x7f]/.test(path)) tab.cwd = path;
    } catch { }
    return true;
  });
  highlight(tab);
  term.onBell(() => {
    pane.classList.add('bell');
    setTimeout(() => pane.classList.remove('bell'),180);
  });
  // Only what the person types or pastes is shared with other sessions, never the terminal's own
  // replies (cursor position, device attributes, focus and mouse reports).
  const typing = () => { tab.typed = performance.now(); };
  for (const type of ['keydown','keypress','beforeinput','compositionend']) screen.addEventListener(type,typing,true);
  term.onData(text => {
    if (tab.status !== 'connected') return;
    call('input', { id, text });
    if (performance.now()-(tab.typed || 0) < 250 && !/^\x1b\[(<|M|[IO]$)/.test(text)) mirror(tab,text);
  });
  screen.addEventListener('paste', event => {
    event.preventDefault();
    event.stopImmediatePropagation();
    paste(tab,event.clipboardData.getData('text'));
  }, true);
  screen.oncontextmenu = async event => {
    event.preventDefault();
    if (!copySelection(tab,true)) await pasteClipboard(tab);
  };
  // A program that reads the mouse gets the drag instead of the selection; say once how to select.
  let pressed;
  screen.addEventListener('mousedown',event => {
    pressed = event.button === 0 && term.modes.mouseTrackingMode !== 'none' ? event : null;
  },true);
  screen.addEventListener('mouseup',event => {
    if (!pressed || tab.mouseHint || term.hasSelection()) return;
    if (Math.hypot(event.clientX-pressed.clientX,event.clientY-pressed.clientY) < 20) return;
    tab.mouseHint = true;
    hint(tab,system.os === 'macos' ? 'selectHintMac' : 'selectHint');
  },true);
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
    if (event.type === 'keydown' && !event.altKey) {
      const mac = system.os === 'macos';
      // On a Mac Ctrl+C always interrupts and Cmd+C copies.
      const copies = !event.shiftKey && (event.code === 'KeyC' ? (mac ? event.metaKey && !event.ctrlKey : event.ctrlKey && !event.metaKey) :
        event.code === 'Insert' && event.ctrlKey);
      if (copies && copySelection(tab,!mac)) { event.preventDefault(); return false; }
      // The main window handles its own shortcuts; the detached one has only the terminal.
      if (tab.floating && event.ctrlKey && event.shiftKey && (event.code === 'KeyC' || event.code === 'KeyV')) {
        event.preventDefault();
        if (event.code === 'KeyC') copySelection(tab);
        else pasteClipboard(tab);
      }
    }
    return !(event.ctrlKey && event.shiftKey);
  });
  if (now) {
    activate(tab);
    connect(tab);
  }
  return tab;
}

export function shortcut(code) {
  if (!active?.term) return;
  switch (code) {
    case 'KeyS': toggleFiles(active); break;
    case 'KeyC': copySelection(active); break;
    case 'KeyV': pasteClipboard(active); break;
    case 'KeyF': search(active); break;
  }
}

export async function workspaces() {
  const key = 'profileSets';
  let sets = [];
  try {
    const items = preference('sets',JSON.parse(localStorage.getItem(key) || '[]'));
    sets = items.filter(s => typeof s.name === 'string' && Array.isArray(s.ids)).slice(0,30);
  } catch { return notify('invalid'); }
  const holder = el('div','stack');
  const name = input('name');
  name.maxLength = 55;
  const error = el('small','error');
  const stored = sessions().filter(s => state.profiles.some(p => p.id === s.profile.id && !p.shared && !p.rdp?.external));
  const persistSets = async () => {
    try { await remember('sets',sets); localStorage.removeItem(key); draw(); }
    catch { error.textContent = t('denied'); }
  };
  function draw() {
    holder.replaceChildren();
    for (const set of sets) {
      const profiles = set.ids.map(id => state.profiles.find(p => p.id === id && !p.rdp?.external && !p.shared)).filter(Boolean);
      const launch = button('resumeTab',() => {
        if (profiles.length + tabs.size > 20) { error.textContent = t('workspaceLimit'); return; }
        holder.closest('dialog').close();
        const opened = profiles.map(profile => openTab(profile,'',false));
        grid = !!set.grid;
        ratio = set.ratio ?? 50;
        orientation = opened.length > 1 && !opened.some(s => s.profile.rdp) && ['horizontal','vertical'].includes(set.direction) ? set.direction : '';
        companion = orientation ? opened[1] : null;
        activate(opened[0]);
      },'PanelsTopLeft','icon');
      launch.disabled = !profiles.length;
      holder.append(el('div','serviceRow',el('div','grow',el('strong','',set.name),
        el('small','',profiles.map(p => p.name).join(' · ') || t('nothing'))),launch,
        button('remove',async () => {
          if (!await confirmAction('remove',set.name,'remove')) return;
          sets = sets.filter(other => other !== set);
          persistSets();
        },'Trash2','icon')));
    }
  }
  draw();
  const save = button('save',() => {
    const label = name.value.trim();
    if (!label || sets.some(s => s.name === label)) { error.textContent = t('invalid'); return; }
    if (sets.length >= 30 || stored.length > 20) { error.textContent = t('workspaceLimit'); return; }
    const ids = [...new Set([active,companion,...stored])].filter(s => stored.includes(s)).map(s => s.profile.id);
    sets.push({name:label,ids,direction:orientation,ratio,grid});
    error.textContent = name.value = '';
    persistSets();
  },'Save');
  save.disabled = !stored.length;
  await modal('workspaces',[el('p','hint',t('workspaceHint')),holder,error,el('div','row',name,save)],[['close','']]);
}
