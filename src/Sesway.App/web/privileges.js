import {el,t,button,input,icon,call,modal,notify} from './ui.js';
import {target,choice,remote,sheet,task} from './workbench.js';
import {configure} from './security.js';

export const available = p => !p.legacy && !p.wsl && !p.powerShell && !p.rdp && !p.vnc && p.sudo !== 'off';
const granted = tab => tab.sudoUntil > Date.now();

export async function credentials(tab,data) {
  const field = input('sudoPassword','','password');
  const remember = input('sudoRemember','','checkbox');
  const save = input('sudoSave','','checkbox');
  const entries = [['manual',t('sudoEnter')]];
  if (data.saved) entries.push(['saved',t('sudoVault')]);
  if (data.reuse) entries.push(['ssh',t('sudoReuse')]);
  const source = choice('sudoSource',entries,data.reuse ? 'ssh' : data.saved ? 'saved' : 'manual');
  const saveRow = el('label','row',save,t('sudoSave'));
  const message = el('small','error');
  const description = [t(data.action),data.verb,data.name].filter(Boolean).join(' · ');
  const body = [el('strong','mono',target(tab)),el('p','sudoDescription',description),source,field,
    el('label','row',remember,t('sudoRemember')),saveRow,el('small','hint',t('sudoHint')),message];
  source.hidden = entries.length < 2;
  source.onchange = () => {
    field.value = '';
    field.hidden = source.value !== 'manual';
    saveRow.hidden = field.hidden || !data.canSave;
    save.checked = false;
  };
  source.onchange();
  try {
    const dialog = modal('sudoAuthorize',body,[['cancel',''],['continue','ok','primary']],field.hidden ? source : field,async () => {
      if (!field.hidden && (!field.value || /[\0\r\n]/.test(field.value) || new TextEncoder().encode(field.value).length > 1024)) {
        message.textContent = t('invalid'); return false;
      }
      if (save.checked && !(await call('security')).configured && !await configure()) return false;
      return true;
    });
    tab.sudoPrompt = field.closest('dialog');
    if (!await dialog) return '';
    return JSON.stringify({source:source.value,password:field.value,remember:remember.checked,save:save.checked});
  } finally { field.value = ''; tab.sudoPrompt = null; }
}

export function sudoButton(tab) {
  const control = button('sudoManage',() => manageSudo(tab));
  function paint() {
    const left = Math.max(0,Math.ceil((tab.sudoUntil-Date.now())/1000)) || 0;
    const clock = [Math.floor(left/60),left%60].map(n => String(n).padStart(2,'0')).join(':');
    const label = tab.isRoot ? 'ROOT' : left ? 'SUDO · '+clock : t('sudoManage');
    control.classList.toggle('sudoActive',!!left || tab.isRoot);
    control.replaceChildren(icon(left || tab.isRoot ? 'ShieldCheck' : 'Shield'),label);
    control.title = left ? t('sudoDrop') : t('sudoManage');
    if (left && control.isConnected) setTimeout(paint,1000);
  }
  paint();
  if (granted(tab)) setTimeout(paint,500);
  return control;
}

export async function manageSudo(tab) {
  if (tab.isRoot) return notify('sudoRoot');
  if (granted(tab)) {
    try { await call('sudoRevoke',{id:tab.id}); } catch(e) { notify(e); }
    return;
  }
  const ui = sheet(tab,'sudoManage','Shield');
  const run = task(ui);
  ui.content.append(el('div','resourceBody',el('strong','mono',target(tab)),
    el('p','',t('sudoProbeHint')),el('p','hint',t('sudoHint'))));
  const start = button('sudoProbe',() => run(async signal => {
    const result = await remote(tab,{action:'sudoProbe'},signal);
    if (signal.aborted) return;
    if (result.text === 'root') { tab.isRoot = true; window.dispatchEvent(new Event('workspace')); }
    ui.dialog.close();
    notify(tab.isRoot ? 'sudoRoot' : granted(tab) ? 'sudoActive' : 'sudoVerified',true);
  }),'ShieldCheck','primary');
  ui.bottom.append(start);
  start.focus();
}
