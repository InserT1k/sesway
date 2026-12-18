import { el, button, input, t, state, call, settings, modal, confirmAction } from './ui.js';

export async function configure(changing = false) {
  const current = input('currentMaster','','password');
  const password = input('master','','password');
  const again = input('confirmMaster','','password');
  const error = el('p','error');
  const fields = changing ? [current,password,again] : [password,again];
  try {
    return await modal(changing ? 'changeMaster' : 'setupMaster',[
      el('p','hint',t('masterHint')),...fields,error
    ],[['cancel',''],['save','yes','primary']],fields[0],async () => {
      if (password.value.length < 12 || !password.value.trim() || password.value !== again.value) {
        error.textContent = t('mismatch');
        return false;
      }
      await call('master',{ current:current.value,password:password.value });
      return true;
    });
  } finally { for (const field of fields) field.value = ''; }
}

export async function lock() {
  if (!(await call('security')).configured && !await configure()) return;
  await call('lock');
}

export async function securityPane(policy) {
  const pane = el('div','stack');
  async function draw() {
    const { configured,saved } = await call('security');
    const setup = button(configured ? 'changeMaster' : 'setupMaster',async () => {
      if (await configure(configured)) await draw();
    },'ShieldCheck',configured ? '' : 'primary');
    pane.replaceChildren(el('p','hint',t('vaultHint')),setup);
    const privacy = input('capturePrivacy','','checkbox');
    privacy.checked = await call('capturePrivacy');
    const error = el('p','error');
    privacy.onchange = async () => {
      privacy.disabled = true;
      error.textContent = '';
      try { privacy.checked = await call('capturePrivacy',{enabled:privacy.checked}); }
      catch (e) { privacy.checked = !privacy.checked; error.textContent = t(e); }
      finally { privacy.disabled = false; }
    };
    pane.append(el('label','row',privacy,t('capturePrivacy')),el('p','hint',t('privacyHint')),error);
    if (!configured) return;
    const minutes = el('select');
    for (const n of [0,1,5,10,15,30,60]) minutes.add(new Option(n ? n+' '+t('minutes') : t('manual'),n));
    minutes.value = state.lockMinutes;
    minutes.onchange = () => settings({ lockMinutes:Number(minutes.value) });
    pane.append(el('label','',t('idle'),minutes),button('lock',lock,'LockKeyhole'),el('h3','',t('stored')));
    if (policy.disablePasswordSaving) pane.append(el('p','warning',t('managedPolicy')));
    if (!saved.length) pane.append(el('p','hint',t('noSecrets')));
    for (const profileId of saved) {
      const p = state.profiles.find(p => p.id === profileId);
      const name = p?.name ?? profileId;
      pane.append(el('div','row',el('strong','cut grow',name),button('forgetSecret',async () => {
        if (!await confirmAction('forgetSecret',name,'remove')) return;
        await call('forgetSecret',{ profileId });
        await draw();
      },'Trash2','icon error')));
    }
  }
  await draw();
  return pane;
}
