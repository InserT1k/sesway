import { preference,update,notify,el, button, input, t, state, call, settings, modal, confirmAction, system } from './ui.js';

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
    const { configured,saved,sudo = [] } = await call('security');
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
    if (system.capturePrivacy) pane.append(el('div','group',el('label','row',t('capturePrivacy'),privacy)),el('p','hint',t('privacyHint')));
    pane.append(error);
    if (!policy.disableProfiles) pane.append(el('div','row',
      ...['backupSettings','restoreSettings'].map(op => button(op,async () => {
        const password = input('master','','password');
        const again = input('confirmMaster','','password');
        const backup = op === 'backupSettings';
        const message = el('small','error');
        try {
          const done = await modal(op,[el('p','warning',t('backupHint')),password,...(backup ? [again] : []),message],
            [['cancel',''],['continue','go','primary']],password,async () => {
              if (password.value.length < 12 || backup && password.value !== again.value) {
                message.textContent = t('mismatch'); return false;
              }
              try { await call(op,{password:password.value}); return true; }
              catch(e) { message.textContent = t(e); return false; }
            });
          if (!done) return;
          if (backup) error.textContent = t('saved');
          else { await update('load'); pane.closest('dialog')?.close(); notify('saved'); }
        } finally { password.value = again.value = ''; }
      },op === 'backupSettings' ? 'Download' : 'Upload'))));
    if (!configured) return;
    const hello = input('Windows Hello','','checkbox');
    hello.checked = preference('hello',false);
    hello.onchange = async () => {
      hello.disabled = true;
      try { await call('hello',{enable:hello.checked}); await update('load'); }
      catch(e) { hello.checked = !hello.checked; error.textContent = t(e); }
      finally { hello.disabled = false; }
    };
    const minutes = el('select');
    for (const n of [0,1,5,10,15,30,60]) minutes.add(new Option(n ? n+' '+t('minutes') : t('manual'),n));
    minutes.value = state.lockMinutes;
    minutes.onchange = () => settings({ lockMinutes:Number(minutes.value) });
    pane.append(el('div','group',...(system.hello ? [el('label','row',t('useHello'),hello)] : []),el('label','row',t('idle'),minutes)),button('lock',lock,'LockKeyhole'),el('h3','',t('stored')));
    if (policy.disablePasswordSaving) pane.append(el('p','warning',t('managedPolicy')));
    for (const profileId of sudo) {
      const name = state.profiles.find(p => p.id === profileId)?.name || profileId;
      pane.append(el('div','row',el('strong','cut grow','sudo · '+name),button('forgetSecret',async () => {
        if (!await confirmAction('forgetSecret','sudo · '+name,'remove')) return;
        await call('forgetSudo',{profileId});
        await draw();
      },'Trash2','icon error')));
    }
    if (!saved.length && !sudo.length) pane.append(el('p','hint',t('noSecrets')));
    for (const profileId of saved) {
      const p = state.profiles.find(p => p.id === profileId);
      const name = p?.name ?? profileId;
      pane.append(el('div','row',el('strong','cut grow',name),...(!policy.disablePasswordSaving ? [button('copySecret',async () => {
        if (!await confirmAction('copySecret',name+' · 20 s','continue')) return;
        try { await call('copySecret',{profileId}); } catch(e) { notify(e); }
      },'Copy','icon')] : []),button('forgetSecret',async () => {
        if (!await confirmAction('forgetSecret',name,'remove')) return;
        await call('forgetSecret',{ profileId });
        await draw();
      },'Trash2','icon error')));
    }
  }
  await draw();
  return pane;
}
