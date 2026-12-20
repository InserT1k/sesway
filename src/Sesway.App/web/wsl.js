import { el,button,input,t,call,modal } from './ui.js';

export function describe(profile,distribution) {
  if (profile.wsl) {
    const { user,directory } = profile.wsl;
    return (user ? user+'@' : '')+(distribution || profile.wsl.distribution || t('wslDefault'))+' · '+(directory || '~');
  }
  if (profile.powerShell && !profile.powerShell.remote) return t('thisPC');
  return (profile.user || !profile.vnc ? profile.user+'@' : '')+profile.host+':'+profile.port;
}

function problem(catalog) {
  return !catalog.available ? 'noWsl' : !catalog.names.length ? 'noDistro' : '';
}

export async function launchWsl(launch,choose = false) {
  const catalog = await call('wslList');
  const error = problem(catalog);
  if (error) {
    const result = await modal('wsl',[el('p','',t(error)),el('p','hint',t('wslSetup')),
      el('pre','','wsl --list --verbose\nwsl --install -d Ubuntu')],[['close',''],['retry','retry','primary']]);
    if (result === 'retry') return launchWsl(launch,choose);
    return;
  }
  let distribution = catalog.defaultName;
  if (choose || !distribution) {
    const field = el('select');
    field.setAttribute('aria-label',t('wslDistro'));
    for (const name of catalog.names)
      field.add(new Option(name+(name === distribution ? ' · '+t('wslDefault') : ''),name));
    if (distribution) field.value = distribution;
    if (!await modal('wslChoose',[el('label','',t('wslDistro'),field)],
      [['cancel',''],['connect','yes','primary']],field,() => true)) return;
    distribution = field.value;
  }
  launch({ name:'WSL · '+distribution,host:'localhost',user:'WSL',wsl:{ distribution,user:'',directory:'~' } });
}

export function wslFields(options) {
  const distro = el('select','grow');
  const user = input('wslUser',options?.user || '');
  const directory = input('wslDirectory',options?.directory || '~');
  const hint = el('small','wide hint');
  const reload = button('refresh',load,'RefreshCw','icon');
  const root = el('div','fields',el('label','wide',t('wslDistro'),el('div','row',distro,reload)),
    el('label','',t('wslFolder'),directory),el('label','',t('wslLogin'),user),hint);
  let requested = false;
  distro.setAttribute('aria-label',t('wslDistro'));
  distro.add(new Option(t('wslDefault'),''));
  if (options?.distribution) distro.add(new Option(options.distribution,options.distribution,true,true));
  user.maxLength = 128;
  async function load() {
    const selected = distro.value;
    requested = reload.disabled = distro.disabled = true;
    hint.textContent = t('busy');
    try {
      const catalog = await call('wslList');
      const suffix = catalog.defaultName ? ' · '+catalog.defaultName : '';
      distro.replaceChildren(new Option(t('wslDefault')+suffix,''));
      for (const name of catalog.names) distro.add(new Option(name,name));
      const missing = selected && !catalog.names.includes(selected);
      if (missing) distro.add(new Option(selected,selected));
      distro.value = selected;
      hint.textContent = t(problem(catalog) || (missing ? 'missingDistro' : 'wslHint'));
    } catch (error) { hint.textContent = t(error); }
    finally { reload.disabled = distro.disabled = false; }
  }
  function value() {
    user.setCustomValidity(!user.value.trim() || /^(?!-)[a-zA-Z0-9_.\-$]+$/.test(user.value.trim()) ? '' : t('invalid'));
    const path = directory.value.trim() || '~';
    directory.setCustomValidity(path === '~' || /^\/[^"\\\x00-\x1f]*$/.test(path) ? '' : t('wslHint'));
    if (!user.reportValidity() || !directory.reportValidity()) return null;
    return { distribution:distro.value,user:user.value.trim(),directory:path };
  }
  return { root,value,toggle(visible) {
    root.hidden = !visible;
    if (visible && !requested) load();
  } };
}
