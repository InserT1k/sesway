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
    ['importAnsible','ansible','Ansible'],['importMremoteng','mremoteng','mRemoteNG'],['importRdcman','rdcman','RDCMan (.rdg)'],['importRdp','rdp','.rdp']]) {
    const b = button(label,() => run(format),'FileInput');
    b.lastChild.replaceWith(name);
    controls.append(b);
  }
  const exporter = button('export',() => run('export'),'FileOutput');
  const exportRow = el('div','row exportRow',el('span','grow hint',t('exportHint')),exporter);
  await modal('exchange',[el('h3','',t('importSection')),controls,el('h3','',t('exportSection')),exportRow,message,report],[['close','']]);
}

function previewForm({ profiles,warnings,jumps }) {
  const panel = el('div','',el('h3','',t('preview')));
  if (warnings.length) panel.append(el('pre','warning',warnings.join('\n')));
  if (!profiles.length) return el('div','',panel,el('p','hint',t('importEmpty')));
  const rows = profiles.map((profile,index) => {
    const name = input('name',profile.name);
    name.className = 'grow';
    const decision = el('select');
    decision.setAttribute('aria-label',profile.name);
    const choose = () => {
      const exists = state.profiles.some(p => p.name.toLowerCase() === name.value.trim().toLowerCase());
      decision.replaceChildren(new Option(t('skip'),'skip'),
        new Option(t(exists ? 'update' : 'add'),exists ? 'replace' : 'add'));
      decision.selectedIndex = exists ? 0 : 1;
    };
    name.oninput = choose;
    choose();
    const jump = jumps?.[index];
    panel.append(el('p','mono',describe(profile)+(jump ? ' · ProxyJump '+jump : '')),
      el('div','row',name,decision));
    return { profile, name, decision, jump };
  });
  // A renamed bastion row keeps its link: map the original alias to the name being saved.
  const renamed = () => new Map(rows.map(row => [row.profile.name.toLowerCase(),row.name.value.trim()]));
  const error = el('p','error');
  const submit = button('import',async () => {
    submit.disabled = true;
    try {
      await update('import',{
        profiles:rows.map(row => ({ ...row.profile,name:row.name.value.trim() })),
        decisions:rows.map(row => row.decision.value),
        ...(jumps ? { jumps:rows.map(row => row.jump ? renamed().get(row.jump.toLowerCase()) ?? row.jump : null) } : {})
      });
      panel.closest('dialog').close();
    } catch (e) { error.textContent = t(e); }
    finally { submit.disabled = false; }
  },'Import','primary');
  panel.append(error,submit);
  return panel;
}
