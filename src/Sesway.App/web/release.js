import { $, el, t, call, button, preference, remember } from './ui.js';

// Compare dotted versions such as 0.11.0 and 0.12.1.
export function newer(candidate,current) {
  const a = candidate.split('.').map(Number), b = current.split('.').map(Number);
  for (let i = 0; i < 3; i++) if ((a[i] || 0) !== (b[i] || 0)) return (a[i] || 0) > (b[i] || 0);
  return false;
}

function banner(...content) {
  $('#release')?.remove();
  const bar = el('div','',...content,button('close',() => bar.remove(),'X','icon'));
  bar.id = 'release';
  bar.setAttribute('role','status');
  $('#notice').before(bar);
  return bar;
}

async function check(current) {
  const options = preference('updates',{});
  const release = await call('releaseCheck').catch(() => null);
  if (!release || !newer(release.version,current) || options.skipped === release.version) return;
  const bar = banner(el('span','grow',t('updateAvailable').replace('{version}',release.version)),
    button('updateOpen',() => call('openRelease',{ url:release.url }).catch(() => {}),'ExternalLink'),
    button('updateSkip',async () => {
      bar.remove();
      await remember('updates',{ ...preference('updates',{}),skipped:release.version });
    }));
}

// Ask once. Closed networks and offline installs can say no, and the ADMX policy turns it off.
export async function releaseNotice(policy,current) {
  if (policy.disableUpdates) return;
  const { check:enabled } = preference('updates',{});
  if (enabled === false) return;
  if (enabled === true) return check(current);
  const choose = async value => {
    bar.remove();
    await remember('updates',{ ...preference('updates',{}),check:value });
    if (value) await check(current);
  };
  const bar = banner(el('span','grow',t('updateAsk')),
    button('updateEnable',() => choose(true),'Check','primary'),button('updateDecline',() => choose(false)));
}

export function updateToggle(policy) {
  const box = el('input');
  box.type = 'checkbox';
  box.checked = !policy.disableUpdates && preference('updates',{}).check === true;
  box.disabled = policy.disableUpdates;
  box.onchange = () => remember('updates',{ ...preference('updates',{}),check:box.checked });
  return el('label','row',t('updateCheck') + (box.disabled ? ' · ' + t('managedPolicy') : ''),box);
}
