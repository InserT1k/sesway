import { describe } from './wsl.js';
import { el,button,t,call,icon,modal,input } from './ui.js';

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

export function production(tab) {
  return /(^|[,\s/._-])(prod|production|live|прод)($|[,\s/._-])/i.test([tab?.profile.environment,tab?.profile.tags].join(' '));
}

export async function approveProduction(tab) {
  if (!production(tab)) return;
  const field = input('confirmProduction');
  const host = tab.profile.host;
  const error = el('span','error');
  field.required = true;
  const result = await modal('production',[el('p','warning',target(tab)),el('p','hint',t('confirmProduction')),field,error],
    [['cancel',''],['continue','yes','primary']],field,async () => {
      if (field.value.trim() === host) return true;
      error.textContent = t('invalid');
      field.select();
      return false;
    });
  if (result !== 'yes') throw 'cancelled';
}

// Empty list, as in the journal: a quiet icon, what the list holds and how to fill it.
export function emptyList(glyph,title,detail = '') {
  return el('div','logEmpty',icon(glyph),el('strong','',title),detail ? el('span','hint',detail) : '');
}

export function sheet(tab,title,glyph,subtitle = '') {
  const dialog = el('dialog','workbench');
  const toolbar = el('div','workTools');
  const content = el('section','workContent');
  const bottom = el('div','workBottom');
  const feedback = el('div','workFeedback');
  if (production(tab)) subtitle = 'PROD · '+subtitle;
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
  if (/^(replaceYaml|rollback|dockerManage|dockerProject|linuxStopProcess|linuxService|nginxReload|docker(Start|Stop|Restart|Pause|Resume|Policy)|patch|rollout|scale)$/.test(request.action))
    await approveProduction(tab);
  if (signal?.aborted) throw 'cancelled';
  if (tab.status !== 'connected') throw 'disconnected';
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
      const onSuccess = await run(current.signal);
      if (pending === current && !current.signal.aborted) {
        if (typeof onSuccess === 'function') onSuccess();
        else ui.message();
      }
    } catch (e) {
      if (pending !== current || ui.signal.aborted) return;
      // A refusal on this PC changed nothing on the server, so there is nothing to verify there.
      if (write && !['portBusy','invalid','managedPolicy'].includes(e)) ui.message(t(e)+' '+t('verifyResult'));
      else if (write) ui.message(t(e));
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
