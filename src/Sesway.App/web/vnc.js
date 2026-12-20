// VNC desktops in a tab. noVNC speaks RFB and draws on a canvas; Sesway's host only carries the bytes
// of the TCP connection (direct or through an SSH profile). Passwords are typed here for each
// connection, go straight to noVNC and are never saved.
import { RFB } from './vendor/novnc.js';
import { el, t, button, input, call, modal, notify } from './ui.js';

const decode = text => Uint8Array.from(atob(text), c => c.charCodeAt(0));
function encode(bytes) {
  let text = '';
  for (let i = 0; i < bytes.length; i += 0x8000) text += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000));
  return btoa(text);
}

// A WebSocket-shaped channel over the Sesway bridge, which noVNC accepts in place of a socket.
class Channel {
  constructor(id) {
    this.id = id;
    this.binaryType = 'arraybuffer';
    this.protocol = '';
    this.readyState = 'open';
    this.onopen = this.onmessage = this.onclose = this.onerror = null;
  }
  send(data) {
    if (this.readyState !== 'open') return;
    const bytes = data instanceof Uint8Array ? data : new Uint8Array(data);
    call('vncSend', { id:this.id, data:encode(bytes) }).catch(() => {});
  }
  // noVNC closes the socket before it reports why; the reason goes to the host first.
  close() {
    if (this.readyState === 'closed') return;
    this.ended();
    setTimeout(() => call('close', { id:this.id }).catch(() => {}));
  }
  ended() {
    if (this.readyState === 'closed') return;
    this.readyState = 'closed';
    // Like a real socket, report the close after the current call has returned.
    setTimeout(() => this.onclose?.({ code:1000, reason:'', wasClean:true }));
  }
}

const quality = { auto:[6,2], high:[9,0], low:[3,9] };

function apply(tab) {
  const { rfb, profile:{ vnc } } = tab;
  if (!rfb) return;
  const scale = tab.vncScale ?? vnc.scale ?? 'fit';
  rfb.viewOnly = !!vnc.viewOnly;
  rfb.scaleViewport = scale !== 'none';
  rfb.resizeSession = scale === 'resize';
  rfb.clipViewport = false;
  [rfb.qualityLevel, rfb.compressionLevel] = quality[vnc.quality] || quality.auto;
}

async function credentials(tab, types) {
  const fields = {};
  const body = [el('strong','mono',tab.profile.host + ':' + tab.profile.port)];
  if (types.includes('username')) body.push(fields.username = input('user', tab.profile.user || ''));
  if (types.includes('target')) body.push(fields.target = input('vncTarget'));
  body.push(fields.password = input('password', '', 'password'));
  body.push(el('p','hint',t('vncPasswordHint')));
  const first = types.includes('username') && !tab.profile.user ? fields.username : fields.password;
  const ok = await modal('vncPassword', body, [['cancel',''],['connect','submit','primary']], first, () => true);
  const result = ok ? Object.fromEntries(Object.entries(fields).map(([key, field]) => [key, field.value])) : null;
  fields.password.value = '';
  return result;
}

// Called when the host has opened the TCP connection.
export function startVnc(tab) {
  stopVnc(tab);
  const channel = new Channel(tab.id);
  const rfb = new RFB(tab.screen, channel, { shared:true });
  tab.channel = channel;
  tab.rfb = rfb;
  tab.vncError = '';
  let reported = false;
  const report = state => {
    if (reported || tab.rfb !== rfb) return;
    reported = true;
    call('vncState', { id:tab.id, state }).catch(() => {});
  };
  rfb.background = 'var(--surface-1)';
  rfb.focusOnClick = true;
  apply(tab);
  rfb.addEventListener('credentialsrequired', async ({ detail }) => {
    const answer = await credentials(tab, detail?.types || ['password']);
    if (tab.rfb !== rfb) return;
    if (answer) rfb.sendCredentials(answer);
    else { tab.vncError = 'cancelled'; rfb.disconnect(); }
  });
  rfb.addEventListener('securityfailure', ({ detail }) => {
    if (tab.rfb !== rfb) return;
    tab.vncError = 'vncAuthFailed';
    tab.vncReason = String(detail?.reason || '').slice(0, 300);
    report(tab.vncError);
  });
  rfb.addEventListener('connect', () => {
    tab.vncReady = true;
    report('ready');
    window.dispatchEvent(new Event('activeTab'));
    if (tab.pane.classList.contains('current')) rfb.focus();
  });
  rfb.addEventListener('desktopname', ({ detail }) => { tab.desktopName = String(detail?.name || '').slice(0, 120); });
  rfb.addEventListener('clipboard', ({ detail }) => {
    if (tab.profile.vnc.clipboard && typeof detail?.text === 'string' && detail.text.length <= 200000) {
      tab.lastClipboard = detail.text;
      call('copy', { text:detail.text }).catch(() => {});
    }
  });
  rfb.addEventListener('disconnect', ({ detail }) => {
    // A late close of an earlier connection must not touch the one that replaced it.
    if (tab.rfb && tab.rfb !== rfb || detail?.clean || tab.vncError) return;
    tab.vncError = tab.vncReady ? 'disconnected' : 'vncProtocol';
    if (!tab.vncReady) report(tab.vncError);
  });
  // With clipboard sharing on, the remote side gets the local clipboard when the screen takes focus.
  tab.shareClipboard = async () => {
    if (!tab.profile.vnc.clipboard || tab.rfb !== rfb || !tab.vncReady || rfb.viewOnly) return;
    const text = await call('clipboard').catch(() => '');
    if (text && text !== tab.lastClipboard && text.length <= 200000 && tab.rfb === rfb) {
      tab.lastClipboard = text;
      rfb.clipboardPasteFrom(text);
    }
  };
  tab.screen.addEventListener('focusin',tab.shareClipboard);
}

export function feedVnc(tab, data) {
  tab.channel?.onmessage?.({ data:decode(data).buffer });
}

// The host connection ended: let noVNC see the socket close and drop the canvas.
export function stopVnc(tab) {
  const { channel } = tab;
  tab.rfb = tab.channel = null;
  if (tab.shareClipboard) tab.screen.removeEventListener('focusin',tab.shareClipboard);
  tab.shareClipboard = null;
  tab.vncReady = false;
  // A closed socket makes noVNC tear itself down; disconnect() on top of that only waits and times out.
  channel?.ended();
  tab.screen.replaceChildren();
}

export function focusVnc(tab) { tab.rfb?.focus(); }

// Tools above a connected VNC tab: system keys, sending text, and how the screen fits the tab.
export function vncTools(tab) {
  const items = [];
  const rfb = tab.rfb;
  if (!rfb || !tab.vncReady) return items;
  if (!tab.profile.vnc.viewOnly) {
    items.push(button('ctrlAltDel', () => { rfb.sendCtrlAltDel(); rfb.focus(); }, 'Keyboard', 'keep'));
    items.push(button('vncPaste', async () => {
      const text = await call('clipboard').catch(() => '');
      if (!text) return notify('vncClipboardEmpty');
      if (text.length > 200000) return notify('invalid');
      rfb.clipboardPasteFrom(text);
      rfb.focus();
    }, 'ClipboardPaste', 'keep'));
  }
  const chosen = tab.profile.vnc.scale ?? 'fit';
  const scale = tab.vncScale ?? chosen;
  const next = scale !== 'none' ? 'none' : chosen === 'none' ? 'fit' : chosen;
  const size = button(scale === 'none' ? 'vncFit' : 'vncActual', () => {
    tab.vncScale = next;
    apply(tab);
    window.dispatchEvent(new Event('activeTab'));
    rfb.focus();
  }, scale === 'none' ? 'Minimize2' : 'Maximize2', 'icon');
  items.push(el('span','grow'));
  if (tab.profile.vnc.viewOnly) items.push(el('span','hint vncNote',t('vncViewOnly')));
  items.push(size);
  return items;
}
