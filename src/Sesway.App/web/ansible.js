import { el, t, input, button, call, modal, state, system, preference, remember } from './ui.js';

// Ansible from Sesway: the chosen profiles become a temporary inventory on the control node,
// and the playbook or command runs in an ordinary terminal tab there. Nothing here stores passwords.
const usable = p => !p.powerShell && !p.wsl && !p.rdp && !p.vnc;
const quote = text => "'"+text.replaceAll("'","'\\''")+"'";
const inventoryFile = '~/.cache/sesway/inventory.yml';

export function scopeOf(folder) {
  return state.profiles.filter(p => usable(p) && (folder == null || p.group === folder || p.group.startsWith(folder+'/')));
}

// The line typed into the control node's shell. It writes the inventory with private permissions,
// clears the screen, then runs Ansible; without Ansible it says how to install it.
export function commandLine({ inventory,mode,target,check,askPass,askBecome,wslPath,missing }) {
  const flags = (askPass ? ' -k' : '')+(askBecome ? ' -K' : '');
  const playbook = wslPath && /^[a-z]:\\/i.test(target) ? '"$(wslpath -u '+quote(target)+')"' : quote(target);
  const run = mode === 'playbook'
    ? 'ansible-playbook -i '+inventoryFile+' '+playbook+(check ? ' --check --diff' : '')+flags
    : 'ansible all -i '+inventoryFile+' -m ansible.builtin.shell -a '+quote(target)+flags;
  const bytes = new TextEncoder().encode(inventory);
  const encoded = btoa(Array.from(bytes,b => String.fromCharCode(b)).join(''));
  return ' if command -v ansible >/dev/null 2>&1; then (umask 077 && mkdir -p ~/.cache/sesway && printf %s '+quote(encoded)+
    ' | base64 -d > '+inventoryFile+') && { clear 2>/dev/null; '+run+'; }; else echo '+quote(missing)+'; fi\r';
}

export async function ansible({ folder = null,launch,policy }) {
  const saved = preference('ansible',{});
  const folders = [...new Set(state.profiles.filter(usable).map(p => p.group).filter(Boolean))].sort((a,b) => a.localeCompare(b,state.language));
  const scope = el('select');
  scope.setAttribute('aria-label',t('ansibleHosts'));
  scope.add(new Option(t('ansibleAll'),''));
  for (const name of folders) scope.add(new Option(name,name));
  scope.value = folder ?? '';
  const count = el('small','hint');

  const local = system.os === 'windows' ? (system.wsl && !policy.disableWsl) : !policy.disablePowerShell;
  const control = el('select');
  control.setAttribute('aria-label',t('ansibleControl'));
  if (local) control.add(new Option(t('ansibleLocal'),'local'));
  for (const p of state.profiles.filter(p => usable(p) && !p.legacy).sort((a,b) => a.name.localeCompare(b.name,state.language)))
    control.add(new Option(p.name,p.id));
  control.value = [...control.options].some(o => o.value === saved.control) ? saved.control : control.options[0]?.value ?? '';
  const controlHint = el('small','hint',t('ansibleControlHint'));

  let mode = saved.mode === 'command' ? 'command' : 'playbook';
  const modes = el('div','segments');
  const target = input('ansiblePlaybook',mode === 'playbook' ? saved.playbook ?? '' : saved.command ?? '');
  target.className = 'grow mono';
  const browse = button('browse',async () => {
    try { target.value = await call('ansiblePlaybook'); refresh(); } catch { }
  },'FolderOpen','icon');
  for (const name of ['playbook','command']) {
    const b = button(name === 'playbook' ? 'ansiblePlaybookMode' : 'ansibleCommandMode',() => {
      if (mode === name) return;
      mode = name;
      target.value = (mode === 'playbook' ? saved.playbook : saved.command) ?? '';
      refresh();
      target.focus();
    });
    b.dataset.mode = name;
    modes.append(b);
  }
  const check = input('ansibleCheck','','checkbox');
  const askPass = input('ansibleAskPass','','checkbox');
  const askBecome = input('ansibleAskBecome','','checkbox');
  askBecome.checked = !!saved.askBecome;
  const checkLabel = el('label','row',check,t('ansibleCheck'));
  const preview = el('pre','mono');
  const error = el('p','error');
  const saveInventory = button('ansibleSave',async () => {
    error.textContent = '';
    try { await call('ansibleExport',{ profileIds:scopeOf(scope.value || null).map(p => p.id) }); error.className = 'hint'; error.textContent = t('saved'); }
    catch (e) { error.className = 'error'; error.textContent = t(e); }
  },'FileDown','link');

  function refresh() {
    const hosts = scopeOf(scope.value || null);
    count.textContent = t('ansibleCount').replace('{0}',hosts.length);
    // Profiles with a password ask for it in Ansible too (needs sshpass on the control node).
    askPass.checked = saved.askPass ?? hosts.some(p => p.auth === 'password');
    for (const b of modes.children) {
      b.classList.toggle('chosen',b.dataset.mode === mode);
      b.setAttribute('aria-pressed',b.dataset.mode === mode);
    }
    target.placeholder = t(mode === 'playbook' ? 'ansiblePlaybook' : 'ansibleCommand');
    target.setAttribute('aria-label',target.placeholder);
    browse.hidden = mode !== 'playbook' || control.value !== 'local';
    checkLabel.hidden = mode !== 'playbook';
    controlHint.hidden = control.value !== 'local' || system.os !== 'windows';
    const shown = mode === 'playbook'
      ? 'ansible-playbook -i inventory.yml '+(target.value.trim() || 'site.yml')+(check.checked ? ' --check --diff' : '')
      : 'ansible all -i inventory.yml -m shell -a '+quote(target.value.trim() || 'uptime');
    preview.textContent = shown+(askPass.checked ? ' -k' : '')+(askBecome.checked ? ' -K' : '');
    saveInventory.disabled = !hosts.length;
  }
  scope.onchange = control.onchange = () => { delete saved.askPass; refresh(); };
  target.oninput = check.onchange = askBecome.onchange = refresh;
  askPass.onchange = () => { saved.askPass = askPass.checked; refresh(); };
  refresh();

  const body = [
    el('label','',t('ansibleHosts'),el('div','row',scope,count)),
    el('label','',t('ansibleControl'),control,controlHint),
    modes,
    el('div','row',target,browse),
    el('div','row ansibleOptions',checkLabel,el('label','row',askPass,t('ansibleAskPass')),el('label','row',askBecome,t('ansibleAskBecome'))),
    preview,
    el('div','row',el('span','grow hint',t('ansibleNote')),saveInventory),
    error
  ];
  if (!control.options.length) body.splice(1,1,el('p','warning',t('ansibleNoControl')));
  await modal('ansible',body,[['cancel',''],['ansibleRun','run','primary']],target,async () => {
    const hosts = scopeOf(scope.value || null);
    const text = target.value.trim();
    error.className = 'error';
    if (!hosts.length) { error.textContent = t('ansibleEmpty'); return false; }
    if (!text || !control.value) { error.textContent = t('invalid'); target.focus(); return false; }
    const isLocal = control.value === 'local';
    try {
      const inventory = await call('ansibleInventory',{ profileIds:hosts.map(p => p.id),keyFiles:isLocal && system.os !== 'windows' });
      Object.assign(saved,{ control:control.value,mode,[mode]:text,askBecome:askBecome.checked });
      await remember('ansible',saved).catch(() => {});
      const profile = isLocal
        ? system.os === 'windows'
          ? { name:'Ansible',host:'localhost',user:'WSL',wsl:{ distribution:'',user:'',directory:'~' } }
          : { name:'Ansible',host:'localhost',user:'shell',powerShell:{ shell:'system' } }
        : state.profiles.find(p => p.id === control.value);
      const tab = launch(profile);
      if (!tab) return true;
      if (!isLocal) tab.label = 'Ansible · '+profile.name;
      tab.startup = commandLine({ inventory,mode,target:text,check:check.checked,askPass:askPass.checked,
        askBecome:askBecome.checked,wslPath:isLocal && system.os === 'windows',missing:t('ansibleMissing') });
      return true;
    } catch (e) { error.textContent = t(e); return false; }
  });
}
