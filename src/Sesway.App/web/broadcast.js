import { $, el, t, button, icon, call, notify, state } from './ui.js';
import { approveProduction, production } from './workbench.js';

// Typing into several terminal sessions at once. Keys typed in a marked session go to every marked
// session that is connected. The bar above the terminals names the receivers and stops it in one click.
// Nothing here is saved: after a restart every session receives only its own input again.

const members = new Set();
let on = false;
let all = () => [];
let redraw = () => {};

export function bindBroadcast(sessions, render) { all = sessions; redraw = render; }
export const broadcasting = () => on;
export const joined = tab => on && members.has(tab);
const terminals = () => all().filter(s => s.term);

async function add(tab) {
  if (members.has(tab)) return true;
  // A production server joins only after its host name is typed, as for a pasted multi-line command.
  try { await approveProduction(tab); } catch { return false; }
  if (!on || !all().includes(tab)) return false;
  members.add(tab);
  call('broadcast',tab.profile.id ? { profileId:tab.profile.id } : {}).catch(() => {});
  return true;
}

export async function toggleBroadcast(visible = []) {
  if (on) return stopBroadcast();
  const list = terminals();
  if (list.length < 2) return notify('broadcastHint');
  // Start with what the person sees: the split or grid panes, otherwise every connected terminal.
  const shown = list.filter(s => visible.includes(s));
  const connected = list.filter(s => s.status === 'connected');
  const picks = shown.length > 1 ? shown : connected.length > 1 ? connected : list;
  on = true;
  render();
  for (const tab of picks) await add(tab);
  render();
}

export function stopBroadcast() {
  on = false;
  members.clear();
  render();
}

async function flip(tab) {
  if (members.has(tab)) members.delete(tab);
  else await add(tab);
  render();
}

// A tab was closed: it leaves the group, and with fewer than two terminals there is nothing to share.
export function forget(tab) {
  if (!on) return;
  members.delete(tab);
  if (terminals().length < 2) stopBroadcast();
  else render();
}

export function mirror(source, text) {
  if (!joined(source)) return;
  for (const tab of members) {
    if (tab !== source && tab.status === 'connected') call('input',{ id:tab.id,text }).catch(() => {});
  }
}

function render() {
  drawBar();
  redraw();
}

// Called by renderTabs too, so the count follows sessions that connect or drop.
export function drawBar() {
  let bar = $('#broadcast');
  if (!bar) {
    bar = el('div','');
    bar.id = 'broadcast';
    bar.setAttribute('role','region');
    $('#panes').before(bar);
  }
  bar.hidden = !on;
  bar.replaceChildren();
  if (on) {
    const live = [...members].filter(s => s.status === 'connected').length;
    const title = el('span','broadcastTitle',icon('RadioTower'),el('strong','',t('broadcastOn')),el('b','broadcastCount',String(live)));
    title.title = t('broadcastHelp');
    bar.setAttribute('aria-label',t('broadcastOn')+' · '+live);
    const chips = el('div','broadcastChips');
    for (const tab of terminals()) {
      const member = members.has(tab);
      const chip = el('button','broadcastChip'+(member ? ' on' : '')+(tab.status === 'connected' ? '' : ' idle'),
        icon(member ? 'SquareCheck' : 'Square'),el('span','cut',tab.label || tab.profile.name));
      if (production(tab)) chip.append(el('small','warning','prod'));
      chip.type = 'button';
      chip.title = t(member ? 'broadcastLeave' : 'broadcastJoin')+' · '+(tab.label || tab.profile.name);
      chip.setAttribute('aria-pressed',member);
      chip.onclick = () => flip(tab);
      chips.append(chip);
    }
    const stop = button('broadcastStop',stopBroadcast,'X','broadcastStop');
    stop.title += ' · '+(state.bindings?.broadcast || 'Ctrl+Shift+A');
    stop.setAttribute('aria-label',stop.title);
    bar.append(title,chips,stop);
  }
}
