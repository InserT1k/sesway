import { active } from './sessions.js';
import { emptyList } from './workbench.js';
import { el, button, input, t, state, date, post, call, modal, confirmAction } from './ui.js';

window.addEventListener('session', async ({ detail }) => {
  if (detail.id || detail.kind !== 'passphrase') return;
  const field = input('passphrase','','password');
  const strength = el('meter');
  strength.max = 4;
  strength.setAttribute('aria-label',t('strength'));
  field.oninput = () => {
    const value = field.value;
    strength.value = [value.length >= 10,value.length >= 16,new Set(value).size >= 10,/[^a-z0-9]/i.test(value)].filter(Boolean).length;
  };
  const result = await modal('passphrase',[el('pre','',detail.data),field,strength],
    [['cancel',''],['import','submit','primary']],field,() => true);
  post({ op:'reply',key:detail.key,value:result ? ':'+field.value : '' });
  field.value = '';
});

export async function keyManager() {
  const list = el('div');
  const feedback = el('p','hint');
  const actions = el('div','row wrap',button('generateKey', () => add('generateKey'),'Plus','primary'),
    button('importKey', () => add('importKey'),'Import'));
  actions.style.flexWrap = 'wrap';
  actions.append(button('addAgent',async () => {
    if (await confirmAction('addAgent',t('externalKey'),'continue')) await run(() => call('addAgent'));
  },'KeyRound'));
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
    if (!keys.length) list.append(emptyList('KeyRound',t('emptyKeys'),t('emptyKeysHint')));
    for (const key of keys) {
      const keyId = key.id;
      const profiles = state.profiles.filter(p => p.keyId === keyId).map(p => p.name);
      const rename = button('renameKey',async () => {
        const name = input('name',key.name);
        name.maxLength = 120;
        const ok = await modal('renameKey',[name],[['cancel',''],['save','yes','primary']],name,() => !!name.value.trim());
        if (ok) await run(() => call('renameKey',{ keyId,name:name.value.trim() }));
      },'Pencil','icon');
      const change = button('changePhrase',async () => {
        if (await confirmAction('changePhrase',t('externalKey'),'continue'))
          await run(() => call('changePhrase',{ keyId,name:key.name }));
      },'LockKeyhole','icon');
      const remove = button('remove',async () => {
        if (await confirmAction('remove',key.name + '\n' + key.fingerprint,'remove'))
          await run(() => call('removeKey',{ keyId }));
      },'Trash2','icon');
      remove.disabled = !!profiles.length;
      const install = button('installKey',() => run(() => call('installKey',{ id:active.id,keyId })),'Upload','icon');
      install.disabled = !active || active.status !== 'connected' || !!active.profile.powerShell || !!active.profile.wsl;
      list.append(el('div','row',el('strong','grow cut',key.name),rename,change,install,
        button('copyKey',() => run(() => call('copy',{ text:key.public })),'Copy','icon'),
        button('publicKey',() => run(() => call('publicKey',{ keyId })),'Save','icon'),remove),
        el('pre','',key.public.split(' ')[0] + ' · ' + key.bits + ' · ' + date(key.created) + '\n' + key.fingerprint + '\n' + (key.encrypted == null ? '' : t(key.encrypted ? 'keyProtected' : 'unprotected')) + ' ' + key.comment));
      if (profiles.length) list.append(el('p','hint',t('keyUsed') + ' · ' + profiles.join(', ')));
    }
  }
  await run(async () => {});
  await modal('keys',[actions,feedback,list],[['close','']]);
}
