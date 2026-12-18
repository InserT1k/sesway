import { describe } from './wsl.js';
import { el,button,t,call,icon } from './ui.js';

export function choice(label,entries,current) {
  const field = el('select');
  field.setAttribute('aria-label',t(label));
  field.title = t(label);
  for (const item of entries) {
    const [value,name] = Array.isArray(item) ? item : [item,t(item)];
    field.add(new Option(name,value));
  }
  if (current != null) field.value = current;
  return field;
}

export const target = tab => tab ? describe(tab.profile,tab.distribution) : t('thisPC');

export function sheet(tab,title,glyph,subtitle = '') {
  const dialog = el('dialog','workbench');
  const toolbar = el('div','workTools');
  const content = el('section','workContent');
  const bottom = el('div','workBottom');
  const feedback = el('div','workFeedback');
  const heading = el('h2','cut',t(title));
  const info = el('small','cut mono',[target(tab),subtitle].filter(Boolean).join('   /   '));
  info.title = info.textContent;
  const close = button('close',dismiss,'X','icon');
  const header = el('div','workHeader',el('span','glyph',icon(glyph)),el('div','grow',heading,info),close);
  dialog.setAttribute('aria-label',t(title));
  dialog.append(header,toolbar,feedback,content,bottom);
  document.body.append(dialog);
  const lifetime = new AbortController();
  const ui = { wsl:!!tab?.profile.wsl,dialog,header,heading,info,toolbar,content,bottom,close,signal:lifetime.signal,
    message(text = '',style = 'error',...actions) {
      feedback.className = 'workFeedback '+style;
      feedback.replaceChildren();
      if (text) feedback.append(el('span','grow',text),...actions);
    }, dismiss };
  async function dismiss() {
    if (ui.saving || (ui.guard && !await ui.guard())) return;
    dialog.close();
  }
  dialog.oncancel = e => { e.preventDefault(); dismiss(); };
  dialog.onclose = () => { lifetime.abort(); dialog.remove(); };
  dialog.showModal();
  return ui;
}

export async function remote(tab,request,signal) {
  if (tab.status !== 'connected') throw 'disconnected';
  if (signal?.aborted) throw 'cancelled';
  const requestId = crypto.randomUUID();
  const stop = () => call('stopTool',{ id:tab.id,requestId }).catch(() => {});
  signal?.addEventListener('abort',stop,{ once:true });
  try {
    return await call('server',{ id:tab.id,profileId:tab.profile.id,requestId,request });
  } finally { signal?.removeEventListener('abort',stop); }
}

export function task(ui) {
  let pending;
  ui.signal.addEventListener('abort',() => pending?.abort());
  return async function perform(run,write = false) {
    if (ui.saving || ui.signal.aborted) return;
    pending?.abort();
    const current = pending = new AbortController();
    const retry = button('retry',() => perform(run),'RefreshCw');
    const cancel = button('cancel',() => current.abort(),'X');
    ui.saving = write;
    ui.close.disabled = write;
    ui.toolbar.inert = ui.content.inert = write;
    ui.message(t('busy'),'hint',cancel);
    try {
      await run(current.signal);
      if (pending === current && !current.signal.aborted) ui.message();
    } catch (e) {
      if (pending !== current || ui.signal.aborted) return;
      if (write) ui.message(t(e)+' '+t('verifyResult'));
      else ui.message(t(e),e === 'cancelled' ? 'hint' : 'error',retry);
    } finally {
      if (pending === current) {
        if (current.signal.aborted && !write) ui.message(t('cancelled'),'hint',retry);
        ui.close.disabled = ui.saving = ui.toolbar.inert = ui.content.inert = false;
        pending = null;
      }
    }
  };
}
