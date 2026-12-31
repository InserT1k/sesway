import { describe } from './wsl.js';
import { el, t, input, button, call, update, modal, state } from './ui.js';

export async function exchange() {
  const message = el('p','hint');
  const controls = el('div','row');
  const report = el('div');
  const run = async (format) => {
    message.textContent = t('busy');
    message.className = 'hint';
    report.replaceChildren();
    for (const b of [...controls.children,exporter]) b.disabled = true;
    try {
      if (format === 'export') {
        await call('export');
        message.textContent = t('saved');
      } else {
        const preview = await call('preview',{ format });
        message.textContent = t('importHint')+(['ssh','ansible'].includes(format) ? '' : ' '+t('safeImport'))+
          (['ssh','json','ansible'].includes(format) ? '' : ' '+t('importPasswords'));
        report.append(previewForm(preview));
        report.firstChild.scrollIntoView({ block:'start' });
      }
    } catch (error) {
      message.className = 'error';
      message.textContent = t(error);
    } finally {
      for (const b of [...controls.children,exporter]) b.disabled = false;
    }
  };
  // One tile per source with its short name; the full action stays in the tooltip and for screen readers.
  controls.className = 'sources';
  for (const [label,format,name] of [['importJson','json','Sesway JSON'],['importSSH','ssh','SSH config'],['importPutty','putty','PuTTY'],
    ['importAnsible','ansible','Ansible'],['importMobaxterm','mobaxterm','MobaXterm'],['importMremoteng','mremoteng','mRemoteNG'],['importRdcman','rdcman','RDCMan (.rdg)'],['importRdp','rdp','.rdp']]) {
    const b = button(label,() => run(format),'FileInput');
    b.lastChild.replaceWith(name);
    if (format === 'mobaxterm') b.title += '\n'+t('importMobaHint');
    controls.append(b);
  }
  const exporter = button('export',() => run('export'),'FileOutput');
  const exportRow = el('div','row exportRow',el('span','grow hint',t('exportHint')),exporter);
  await modal('exchange',[el('h3','',t('importSection')),controls,el('h3','',t('exportSection')),exportRow,message,report],[['close','']]);
}

function previewForm({ profiles,warnings,jumps }) {
  const panel = el('div','importPanel',el('h3','',t('preview')));
  if (warnings.length) panel.append(el('pre','warning',warnings.join('\n')));
  if (!profiles.length) return el('div','',panel,el('p','hint',t('importEmpty')));
  // One tick box per server, one per folder and one for everything. A server whose name is taken
  // starts unticked: ticking it replaces the saved profile.
  const tick = label => { const box = input(label,'','checkbox'); box.setAttribute('aria-label',label); return box; };
  const all = tick(t('importAll'));
  const total = el('span','hint');
  const list = el('div','importList',el('label','importHead',all,el('strong','grow',t('importAll')),total));
  const folders = new Map();
  const refresh = () => {
    for (const [box,own] of [[all,rows],...[...folders.values()].map(f => [f.box,f.rows])]) {
      const on = own.filter(row => row.box.checked).length;
      box.checked = on === own.length;
      box.indeterminate = on > 0 && on < own.length;
    }
    total.textContent = rows.filter(row => row.box.checked).length+' / '+rows.length;
  };
  const rows = profiles.map((profile,index) => {
    const name = input('name',profile.name);
    const box = tick(profile.name);
    const taken = el('span','hint',t('importUpdates'));
    const row = { profile, name, box, jump:jumps?.[index],
      exists:() => state.profiles.some(p => p.name.toLowerCase() === name.value.trim().toLowerCase()) };
    const choose = () => { taken.hidden = !row.exists(); box.checked = !row.exists(); };
    name.oninput = () => { choose(); refresh(); };
    box.onchange = refresh;
    choose();
    if (!folders.has(profile.group)) {
      const folder = { box:tick(profile.group || t('importRoot')), rows:[], node:el('section') };
      folder.node.append(el('label','importHead',folder.box,el('strong','grow',profile.group || t('importRoot'))));
      folder.box.onchange = () => { for (const own of folder.rows) own.box.checked = folder.box.checked; refresh(); };
      folders.set(profile.group,folder);
      list.append(folder.node);
    }
    const kind = profile.wsl ? 'WSL' : profile.rdp ? 'RDP' : profile.vnc ? 'VNC' : 'SSH';
    const address = el('span','mono',kind+' · '+describe(profile)+(row.jump ? ' · ProxyJump '+row.jump : ''));
    const line = el('div','importRow',box,name,el('div','importInfo',address,taken));
    if (profile.keyPath) line.lastChild.append(el('span','hint mono',profile.keyPath));
    folders.get(profile.group).rows.push(row);
    folders.get(profile.group).node.append(line);
    return row;
  });
  all.onchange = () => { for (const row of rows) row.box.checked = all.checked; refresh(); };
  refresh();
  panel.append(list);
  const keys = input('importKeys','','checkbox');
  // A renamed bastion row keeps its link: map the original alias to the name being saved.
  const renamed = () => new Map(rows.map(row => [row.profile.name.toLowerCase(),row.name.value.trim()]));
  const error = el('p','error');
  const submit = button('import',async () => {
    submit.disabled = true;
    try {
      await update('import',{
        profiles:rows.map(row => ({ ...row.profile,name:row.name.value.trim() })),
        decisions:rows.map(row => !row.box.checked ? 'skip' : row.exists() ? 'replace' : 'add'),
        keys:keys.checked,
        ...(jumps ? { jumps:rows.map(row => row.jump ? renamed().get(row.jump.toLowerCase()) ?? row.jump : null) } : {})
      });
      panel.closest('dialog').close();
    } catch (e) { error.textContent = t(e); }
    finally { submit.disabled = false; }
  },'Import','primary');
  const bar = el('div','importBar',error,submit);
  if (profiles.some(profile => profile.keyPath)) bar.prepend(el('label','grow',keys,t('importKeys')));
  panel.append(bar);
  return panel;
}
