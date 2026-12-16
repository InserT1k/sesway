import { el, button, input, t, state, date, post, call, modal, confirmAction } from './ui.js';

window.addEventListener('session', async ({ detail }) => {
  if (detail.id || detail.kind !== 'passphrase') return;
  const field = input('passphrase','','password');
  const result = await modal('passphrase',[el('pre','',detail.data),field],
    [['cancel',''],['import','submit','primary']],field,() => true);
  post({ op:'reply',key:detail.key,value:result ? ':'+field.value : '' });
  field.value = '';
});

export async function keyManager() {
  const list = el('div');
  const feedback = el('p','hint');
  const actions = el('div','row',button('importKey', () => add('importKey'),'Import'),
    button('generateKey', () => add('generateKey'),'Plus','primary'));
  async function run(fn) {
    feedback.className = 'hint';
    feedback.textContent = t('busy');
    for (const b of actions.children) b.disabled = true;
    try {
      await fn();
      await refresh();
      feedback.textContent = '';
    } catch (e) {
      feedback.className = 'error';
      feedback.textContent = t(e);
    } finally {
      for (const b of actions.children) b.disabled = false;
    }
  }
  async function add(op) {
    const name = input('name');
    name.maxLength = 120;
    const algorithm = el('select');
    for (const value of ['ed25519','3072','4096'])
      algorithm.add(new Option(value === 'ed25519' ? 'Ed25519' : 'RSA '+value,value));
    const body = [el('label','',t('name'),name)];
    if (op === 'generateKey') body.push(el('label','',t('keyFormat'),algorithm),el('p','hint',t('keyHint')));
    const error = el('p','error');
    const answer = await modal(op,[...body,error],[['cancel',''],['continue','yes','primary']],name,() => {
      if (name.value.trim()) return true;
      error.textContent = t('invalid');
      return false;
    });
    if (answer) await run(() => call(op,{ name:name.value.trim(),algorithm:algorithm.value }));
  }
  async function refresh() {
    const keys = await call('keys');
    list.replaceChildren();
    if (!keys.length) list.append(el('p','hint',t('emptyKeys')));
    for (const key of keys) {
      const keyId = key.id;
      const profiles = state.profiles.filter(p => p.keyId === keyId).map(p => p.name);
      const remove = button('remove',async () => {
        if (await confirmAction('remove',key.name + '\n' + key.fingerprint,'remove'))
          await run(() => call('removeKey',{ keyId }));
      },'Trash2','icon');
      remove.disabled = !!profiles.length;
      list.append(el('div','row',el('strong','grow cut',key.name),
        button('copyKey',() => run(() => call('copy',{ text:key.public })),'Copy','icon'),
        button('publicKey',() => run(() => call('publicKey',{ keyId })),'Save','icon'),remove),
        el('pre','',key.public.split(' ')[0] + ' · ' + key.bits + ' · ' + date(key.created) + '\n' + key.fingerprint));
      if (profiles.length) list.append(el('p','hint',t('keyUsed') + ' · ' + profiles.join(', ')));
    }
  }
  await run(async () => {});
  await modal('keys',[actions,feedback,list],[['close','']]);
}
