import { el,button,input,t,call,confirmAction,state,filterMenu } from './ui.js';
import { sheet,choice,task,remote,target,emptyList } from './workbench.js';
import { logs } from './liveLogs.js';
import { documentEditor } from './editor.js';
import { approveProduction } from './workbench.js';

export const L = (uk,en) => state.language === 'uk' ? uk : en;
const row = (...parts) => el('div','row',...parts);
const hint = value => el('p','hint',value);
const statuses = () => ({
  pass:L('Виконано','Pass'),review:L('Переглянути','Review'),unknown:L('Невідомо','Unknown'),manual:L('Вручну','Manual')
});
const checks = [
  ['rootLogin','4.7','Прямий вхід root заборонений','Direct root login disabled'],
  ['passwordLogin','4.6','Парольний вхід SSH вимкнений','SSH password authentication disabled'],
  ['emptyPassword','4.6','Порожні паролі SSH заборонені','Empty SSH passwords disabled'],
  ['publicKey','4.6','SSH приймає ключі','Public key authentication enabled'],
  ['strictModes','4.6','SSH перевіряє права (StrictModes)','SSH StrictModes enabled'],
  ['attempts','4.6','До 4 спроб входу SSH на з’єднання','At most four SSH authentication attempts per connection'],
  ['forwardX','4.8','X11 forwarding вимкнений','X11 forwarding disabled'],
  ['firewall','4.4','Активний UFW або firewalld','Active UFW or firewalld'],
  ['rootCount','5.4','Один локальний обліковий запис з UID 0','One local UID 0 account'],
  ['passwdMode','4.1','Права /etc/passwd ≤ 644, власник root','/etc/passwd at most 644, owned by root'],
  ['shadowMode','4.1','Права /etc/shadow ≤ 640, власник root','/etc/shadow at most 640, owned by root'],
  ['sshMode','4.1','Права sshd_config ≤ 644, власник root','sshd_config at most 644, owned by root'],
  ['keyFolder','4.6','Власна тека ~/.ssh з правами 700','Own ~/.ssh directory with mode 700'],
  ['authorized','4.6','Власний authorized_keys з правами 600 або 400','Own authorized_keys with mode 600 or 400'],
  ['logging','8.2','Працює служба журналювання','Logging service active'],
  ['auditService','8.5','Працює auditd','auditd active'],
  ['timeSync','8.4','Час синхронізовано через NTP','Clock synchronized via NTP'],
  ['logSpace','8.3','На розділі /var/log зайнято менше 90%','Less than 90% usage on /var/log volume'],
  ['patchTimer','7.3','Активний таймер оновлень APT або DNF','APT or DNF update timer active'],
  ['aslr','10.5','Повна рандомізація адрес пам’яті','Full address space randomization'],
  ['linkPolicy','4.1','Захист символічних посилань','Protected symbolic links'],
  ['hardlinkPolicy','4.1','Захист жорстких посилань','Protected hard links']
];

function report(tab) {
  const current = tab.audit;
  const catalog = tab.catalog;
  const details = checks.map(([key,cis,uk,en]) => ({ key,cis,title:L(uk,en),status:current.results[key] || 'unknown' }));
  return { host:target(tab),timestamp:current.at,stale:!!current.stale,scope:current.scope,details,
    catalog:catalog && {version:catalog.version,sha256:catalog.hash},
    manual:catalog?.items.map(({id}) => ({id,status:current.manual[id] || 'manual'})) };
}
export function securityCheck(tab) {
  const ui = sheet(tab,'linuxAudit','ShieldCheck');
  window.addEventListener('policyChanged',render,{signal:ui.signal});
  const perform = task(ui);
  const filter = input(L('Пошук за назвою або CIS ID','Search by name or CIS ID'));
  filter.className = 'grow';
  const kind = choice('linuxAudit',[['checks',L('Linux · перевірки','Linux checks')],['catalog','CIS Controls · OSCAL']]);
  const level = choice('status',[['',L('Усі стани','All statuses')],...Object.entries(statuses())]);
  const admin = input('sudo','','checkbox');
  const summary = el('div','auditSummary');
  const body = el('div','serviceList');
  const catalogueTools = el('div','workTools',
    button(L('Імпорт OSCAL XML','Import OSCAL XML'),() => loadCatalog(false),'FolderOpen'),
    button(L('Завантажити CIS 8.0','Download CIS 8.0'),() => loadCatalog(true),'Download'));
  const notice = hint('');
  const run = button(L('Перевірити','Check'),scan,'ShieldCheck','primary');
  const save = button('export',async () => {
    try { await call('saveText',{format:'json',text:JSON.stringify(report(tab),null,2)}); }
    catch(e) { if (e !== 'cancelled') ui.message(t(e)); }
  },'Download');
  ui.toolbar.append(kind,filter,filterMenu([level]).node,row(admin,'sudo'),run,button(L('Скрипт аудиту','Audit script'),async () => {
    const view = sheet(tab,'linuxAudit','FileCode2');
    view.content.append(el('pre','scriptPreview',await call('linuxScript',{kind:'check'})));
  },'FileCode2','icon'));
  ui.content.append(catalogueTools,summary,notice,body);
  ui.bottom.append(el('span','grow hint',L('Локальні сигнали не підтверджують відповідності CIS.','Host signals do not establish CIS compliance.')),save);
  if (!tab.profile.wsl) ui.bottom.append(button('harden',() => guard(tab),'Shield'));
  function render() {
    const catalog = tab.catalog;
    const manual = kind.value === 'catalog';
    const current = tab.audit;
    catalogueTools.hidden = !manual;
    save.disabled = !current;
    summary.replaceChildren();
    body.replaceChildren();
    const q = filter.value.trim().toLowerCase();
    notice.className = 'hint auditNote';
    notice.textContent = manual ? (catalog ? 'OSCAL '+catalog.version+' · '+catalog.items.length+' · SHA-256 '+catalog.hash :
      L('Виберіть XML з ідентифікаторами cisc-N або завантажте архівний каталог CIS. Вміст лише для читання.','Choose XML with cisc-N IDs or fetch the archived CIS catalog. Data only.')) :
      L('Перевіряються загальні параметри sshd без Match. Недоступні дані позначені окремо.','Uses global sshd settings without Match. Unavailable evidence is marked separately.');
    if (current?.stale) notice.textContent = L('Політику змінено. Повторіть перевірку.','Policy changed. Run checks again.');
    if (manual && !catalog) return;
    if (!manual && !current) { body.append(hint(L('Натисніть «Перевірити». Зміни не вносяться.','Select Check. No changes will be made.'))); return; }
    const entries = manual ? catalog.items.map(({id,title}) => ({id,title,status:current?.manual[id] || 'manual'})) : report(tab).details;
    for (const [key,label] of Object.entries(statuses())) {
      const count = entries.filter(e => e.status === key).length;
      if (count) summary.append(el('strong',key === 'pass' ? 'accent' : key === 'review' ? 'warning' : 'hint',label+' '+count));
    }
    if (current) summary.append(el('small','hint',new Date(current.at).toLocaleString(state.language)+' · '+current.scope));
    for (const entry of entries) {
      const code = entry.id || entry.cis;
      if (level.value && entry.status !== level.value || !(entry.title+' '+code).toLowerCase().includes(q)) continue;
      const badge = el('span','flag', 'CIS '+code);
      const result = manual ? choice(entry.title,Object.entries(statuses()),entry.status) :
        el('strong',entry.status === 'pass' ? 'accent' : entry.status === 'review' ? 'warning' : 'hint',statuses()[entry.status]);
      if (manual) {
        result.disabled = !current;
        result.onchange = () => { current.manual[code] = result.value; render(); };
      }
      const info = el('div','grow',entry.title);
      if (manual && current) {
        const linked = report(tab).details.filter(d => d.cis === code);
        if (linked.length) info.append(el('small','hint',linked.map(d => d.title+' · '+statuses()[d.status]).join('\n')));
      }
      body.append(el('div','serviceRow',badge,info,result));
    }
    if (!body.childElementCount) body.append(hint(t('nothing')));
  }
  async function loadCatalog(download) {
    if (download && !await confirmAction('CIS Controls 8.0',L('Отримати фіксований XML із raw.githubusercontent.com/CISecurity? Умови CIS — CC BY-NC-ND 4.0. Дані машини не надсилаються.','Fetch pinned XML from raw.githubusercontent.com/CISecurity? CIS terms apply (CC BY-NC-ND 4.0). No machine data is submitted.'),'continue')) return;
    await perform(async signal => {
      const stop = () => call('stopOperation');
      signal.addEventListener('abort',stop,{once:true});
      let next;
      try { next = await call('catalog',{download}); }
      finally { signal.removeEventListener('abort',stop); }
      if (signal.aborted) return;
      if (tab.audit && tab.catalog?.hash !== next.hash) tab.audit.manual = {};
      tab.catalog = next;
      tab.audit ??= {results:{},at:new Date().toISOString(),scope:'manual',manual:{}};
      filter.value = level.value = '';
      render();
    });
  }
  async function scan() {
    const elevated = admin.checked;
    if (elevated && !await confirmAction('sudo',target(tab)+'\n'+L('Аудит буде виконано від root. Права ~/.ssh стосуватимуться його домашньої теки.','Run audit as root. SSH files will refer to its home directory.'),'continue')) return;
    await perform(async signal => {
      const {text} = await remote(tab,{action:elevated ? 'linuxRootCheck' : 'linuxCheck'},signal);
      if (signal.aborted) return;
      const results = {};
      for (const line of text.split(/\r?\n/)) {
        const [key,value] = line.split('\t');
        if (checks.some(c => c[0] === key) && ['pass','review','unknown'].includes(value)) results[key] = value;
      }
      if (!Object.keys(results).length) throw 'metricsUnavailable';
      tab.audit = {results,at:new Date().toISOString(),scope:elevated ? 'sudo' : tab.profile.user,manual:tab.audit?.manual || {}};
      render();
    });
  }
  kind.onchange = () => { level.value = filter.value = ''; render(); };
  filter.oninput = level.onchange = render;
  render();
}

export function guard(tab) {
  const ui = sheet(tab,'harden','Shield');
  const perform = task(ui);
  const actions = [
    ['create',L('Новий користувач','New user')],
    ['ssh',L('Захист SSH','SSH hardening')],
    ['ufw',L('Увімкнути UFW','Enable UFW')],
    ['accept',L('Підтвердити з нового входу','Confirm from a new session')],
    ['revert',L('Відкотити зміни','Roll back changes')]
  ];
  const kind = choice('harden',actions);
  const web = input('HTTP / HTTPS','','checkbox');
  const user = input('wslLogin');
  const key = input('ssh-ed25519 …');
  key.onpaste = event => {
    if (/PRIVATE KEY/.test(event.clipboardData.getData('text'))) {
      event.preventDefault();
      ui.message(t('linuxPublic'));
    }
  };
  const host = input(L('Введіть адресу сервера','Enter the host address'));
  const description = el('p');
  const fields = el('div','stack');
  const apply = button('execute',submit,'ShieldCheck','primary');
  const preview = el('pre','scriptPreview');
  preview.hidden = true;
  const status = el('p','accent');
  ui.toolbar.append(kind,button(L('Переглянути скрипт','Review script'),async () => {
    preview.hidden = !preview.hidden;
    if (!preview.hidden) preview.textContent = await call('linuxScript',{kind:'harden'});
  },'FileCode2'));
  const warning = L('Для SSH та UFW потрібен окремий адміністратор з ключем, sudo, systemd і резервна консоль. Не закривайте поточну сесію. За 5 хвилин сервер запустить відкат, якщо не підтвердити зміни з нового SSH-з’єднання.','SSH and UFW require a non-root admin using a key, sudo, systemd and recovery console access. Keep this session open. Automatic rollback starts in five minutes unless confirmed via a fresh SSH connection.');
  function change() {
    const selected = kind.value;
    host.value = status.textContent = '';
    fields.replaceChildren();
    if (selected === 'create') fields.append(el('label','',L('Ім’я нового користувача','New user name'),user),
      el('label','',L('Відкритий ключ Ed25519','Ed25519 public key'),key));
    if (selected === 'ufw') fields.append(row(web,L('Дозволити TCP 80 та 443 для всіх','Allow TCP 80 and 443 from anywhere')));
    description.textContent = ({
      create:L('Новий локальний користувач без sudo і пароля. Потрібен відкритий ключ Ed25519. Права домашньої теки та .ssh 700, authorized_keys 600. Наявні записи не змінюються.','Create a local user without sudo or password. Requires an Ed25519 public key. Home and .ssh mode 700, authorized_keys 600. Existing accounts are never replaced.'),
      ssh:L('Забороняє root, паролі, інтерактивну автентифікацію та X11, вмикає ключі й StrictModes, до 4 спроб. Не використовуйте з PAM MFA чи нестандартним доступом.','Disables root, password, keyboard-interactive and X11, enables keys and StrictModes, caps attempts at four. Avoid on systems with PAM MFA or custom access.'),
      ufw:L('Лише неактивний UFW без користувацьких правил. Дозволяє SSH з поточної IP-адреси на поточний порт, блокує решту вхідних за замовчуванням. Інші служби можуть стати недоступними. Порти Docker потребують окремої перевірки.','Only inactive UFW without user rules. Allow SSH from the current address to the current port, default deny incoming. Other services may become inaccessible. Check Docker published ports separately.'),
      accept:L('Відкрийте нову SSH-сесію після застосування правил та підтвердьте тут.','Open a new SSH session after applying the rules and confirm here.'),
      revert:L('Скасувати незавершене пробне застосування на сервері.','Cancel the pending server-side trial.')
    })[selected];
    apply.disabled = false;
  }
  async function submit() {
    if (host.value.trim() !== tab.profile.host) return ui.message(t('invalid'));
    const action = kind.value;
    const name = user.value.trim();
    const value = action === 'create' ? key.value.trim().split(/\s+/).slice(0,2).join(' ') : web.checked ? 'web' : 'closed';
    if (action === 'create' && (!/^[a-z_][a-z0-9_-]{0,30}$/.test(name) || !/^ssh-ed25519 [a-zA-Z0-9+/]{68}$/.test(value)))
      return ui.message(t('linuxPublic'));
    const detail = [target(tab),description.textContent,action === 'create' ? name+'\n'+value : action === 'ufw' && web.checked ? 'TCP 80, 443' : ''].join('\n');
    if (!await confirmAction(kind.selectedOptions[0].text,detail,'execute')) return;
    await perform(async signal => {
      status.textContent = '';
      const result = await remote(tab,{action:'linuxPolicy',kind:action,name,value},signal);
      if (signal.aborted) return;
      const flag = result.text.trim().split('\n').pop();
      if (!['created','trial','reverted','accepted'].includes(flag)) throw 'linuxGuardError';
      if (tab.audit) tab.audit.stale = true;
      window.dispatchEvent(new Event('policyChanged'));
      status.textContent = flag === 'trial' ? t('linuxTrial')+' · '+new Date(Date.now()+300000).toLocaleTimeString(state.language) :
        L('Готово. Перевірте стан повторним аудитом.','Done. Run a fresh audit to verify.');
      host.value = key.value = '';
    },true);
  }
  kind.onchange = change;
  change();
  ui.content.append(el('div','resourceBody',el('h3','','Debian / Ubuntu · OpenSSH'),description,fields,
    el('p','warning',warning),preview,
    el('label','',el('span','',L('Для підтвердження введіть адресу сервера ','To confirm, type the server address '),el('strong','mono',tab.profile.host)),host),status));
  ui.bottom.append(el('span','grow hint',L('Зміни лише після підтвердження','Changes require confirmation')),apply);
}

export function admin(tab) {
  const ui = sheet(tab,'linuxAdmin','ServerCog');
  const perform = task(ui);
  const section = choice('linuxAdmin',[
    ['linuxProcesses',L('Процеси','Processes')],['linuxServices','systemd'],
    ['linuxAccounts',L('Користувачі та групи','Accounts and groups')],
    ['linuxTimers','Cron · systemd timers'],['linuxNet',L('Локальні порти','Listening sockets')],
    ['linuxRules','UFW'],['nftables','nftables'],['nginxCheck','Nginx'],['linuxStats',L('Мережа, диски, swap, температура','Network, disks, swap, temperature')]
  ]);
  const filter = input(L('Пошук за PID, назвою чи станом','Search by PID, name or state'));
  filter.className = 'grow';
  const reload = button('refresh',load,'RefreshCw','icon');
  ui.toolbar.append(section,filter,reload,el('span','toolSeparator'),button('databases',() => database(tab),'Database'));
  if (!tab.profile.wsl && !tab.profile.legacy)
    ui.toolbar.append(button('databasePorts',() => databasePorts(tab),'Cable'));
  const extras = el('div','workTools');
  ui.content.before(extras);
  ui.bottom.append(el('span','grow hint',L('Права поточного користувача','Current user permissions')),
    button('linuxAudit',() => securityCheck(tab),'ShieldCheck'));
  if (!tab.profile.wsl) ui.bottom.append(button('harden',() => guard(tab),'Shield'));
  const more = button(L('Показати ще','Show more'),() => { limit += 100; render(); },'ChevronDown');
  let lines = [],limit = 100;
  async function mutate(request) {
    const detail = [target(tab),request.name,request.value].join('\n');
    if (!await confirmAction(request.action === 'linuxStopProcess' ? 'SIGTERM' : 'systemctl',detail,'execute')) return;
    let changed = false;
    await perform(async signal => {
      await remote(tab,request,signal);
      changed = true;
    },true);
    if (changed) load();
  }
  function render() {
    const query = filter.value.toLowerCase();
    const matches = lines.filter(line => line.toLowerCase().includes(query));
    const list = el('div','serviceList');
    ui.content.replaceChildren(list);
    if (section.value === 'nginxCheck' && lines.length) {
      list.append(button('nginx.conf',() => nginxEditor(tab,load),'FileCode2'));
      list.append(button('nginx -t + reload',() => mutate({action:'nginxReload',name:'nginx.service',value:'reload'}),'RefreshCw'));
    }
    if (!matches.length) list.append(hint(t('nothing')));
    for (const line of matches.slice(0,limit)) {
      const [name,owner,cpu,mem,elapsed,...rest] = line.split(/\s+/);
      const label = el('div','grow mono',line);
      const item = el('div','serviceRow',label);
      if (section.value === 'linuxProcesses' && rest.length) {
        const value = rest.join(' ');
        label.replaceChildren(el('strong','',value+' · '+name),el('small','',owner+'   CPU '+cpu+'%   RAM '+mem+'%   '+elapsed));
        if (+name > 1 && /^[a-zA-Z0-9_][a-zA-Z0-9._-]{0,63}$/.test(value))
          item.append(button('SIGTERM',() => mutate({action:'linuxStopProcess',name,value}),'OctagonPause'));
      } else if (section.value === 'linuxServices' && /^[a-zA-Z0-9][a-zA-Z0-9_.@:-]*\.service$/.test(name)) {
        label.replaceChildren(el('strong',cpu === 'active' ? 'accent' : cpu === 'failed' ? 'error' : '',name),el('small','',line.slice(name.length).trim()));
        const verb = choice('systemctl',['restart','start','stop','enable','disable'].map(s => [s,s]));
        item.append(button('liveLogs',() => logs(tab,name,{action:'journal',name}),'ScrollText','icon'),verb,
          button('execute',() => mutate({action:'linuxService',name,value:verb.value}),'Play','icon'));
      }
      list.append(item);
    }
    if (matches.length > limit) list.append(more);
  }
  function load() {
    const action = section.value;
    extras.replaceChildren();
    if (action === 'linuxTimers') extras.append(button('crontab -e',() => cronEditor(tab,load),'Pencil'));
    if (action === 'linuxAccounts') {
      const user = input('wslLogin'), group = input(L('Група Linux','Linux group'));
      const update = async kind => {
        const name = user.value.trim(), value = group.value.trim();
        if (!await confirmAction('gpasswd · '+kind,[target(tab),name,value].join(' · '),'execute')) return;
        await approveProduction(tab);
        await perform(signal => remote(tab,{action:'linuxMembership',kind,name,value},signal),true);
      };
      extras.append(user,group,button('addMember',() => update('add'),'UserPlus'),button('removeMember',() => update('remove'),'UserMinus'));
    }
    extras.hidden = !extras.childElementCount;
    lines = [];
    limit = 100;
    ui.content.replaceChildren();
    perform(async signal => {
      const result = await remote(tab,{action},signal);
      if (signal.aborted) return;
      lines = result.text.split(/\r?\n/).map(line => line.trim()).filter(Boolean);
      if (result.truncated) lines.push('…');
      render();
    });
  }
  filter.oninput = () => { limit = 100; render(); };
  section.onchange = () => {
    filter.value = '';
    filter.placeholder = section.value === 'linuxProcesses' ? L('Пошук за PID, назвою чи станом','Search by PID, name or state') : L('Пошук у списку','Search the list');
    filter.setAttribute('aria-label',filter.placeholder);
    load();
  };
  load();
}

export function databasePorts(tab) {
  const ui = sheet(tab,'databasePorts','Database');
  const services = new Map([[5432,'PostgreSQL'],[3306,'MySQL'],[6379,'Redis']]);
  const pick = choice('databasePorts',[...services].map(([k,v]) => [k,v+' · '+k]));
  const open = button('openPort',async () => {
    const port = Number(pick.value);
    if (await confirmAction('openPort',target(tab)+' · 127.0.0.1:'+port+'\n'+t('portHint'),'continue')) load('open',port);
  },'Plus','primary');
  const body = el('div','serviceList');
  ui.toolbar.append(pick,open,button('refresh',() => load(),'RefreshCw'));
  ui.content.append(el('p','auditNote hint',t('portHint')),body);
  window.addEventListener('session',({detail}) => {
    if (detail.kind === 'portsClosed') body.replaceChildren();
  },{signal:ui.signal});
  async function load(action='list',port=0) {
    ui.toolbar.inert = body.inert = true;
    try {
      const ports = await call('databasePorts',{action,port,id:tab.id,profileId:tab.profile.id});
      body.replaceChildren();
      ui.message();
      for (const item of ports) {
        const address = '127.0.0.1:'+item.local;
        body.append(el('div','serviceRow',el('strong','grow mono',address+' → '+services.get(item.remote)+' · '+item.remote),
          button('copyText',() => call('copy',{text:address}),'Copy','icon'),
          button('close',() => load('close',item.local),'X')));
      }
      if (!ports.length) body.append(emptyList('Database',t('portsEmpty'),t('portsEmptyHint')));
    } catch (e) { ui.message(t(e)); }
    finally { ui.toolbar.inert = body.inert = false; }
  }
  load();
}

export function database(tab) {
  const ui = sheet(tab,'databases','Database');
  const perform = task(ui);
  const db = choice('databases',[['postgres','PostgreSQL'],['mysql','MySQL'],['redis','Redis']]);
  const input = el('textarea','mono');
  input.rows = 7;
  input.maxLength = 65536;
  input.spellcheck = false;
  input.setAttribute('aria-label',t('databases'));
  const out = el('pre');
  ui.content.append(el('div','resourceBody',hint(t('dbRights')),input,out));
  db.onchange = () => { input.value = db.value === 'redis' ? 'PING' : 'SELECT 1;'; out.textContent = ''; };
  db.onchange();
  const execute = button('execute',async () => {
    const value = input.value.trim(),kind = db.value;
    if (!value || !await confirmAction(kind,target(tab)+'\n'+value,'execute')) return;
    await perform(async signal => {
      await approveProduction(tab);
      out.textContent = '';
      const result = await remote(tab,{action:'linuxQuery',kind,value},signal);
      out.textContent = (result.truncated ? '…\n' : '')+(result.text || t('saved'));
    },true);
  },'Play','primary');
  execute.title += ' · Ctrl+Enter';
  input.onkeydown = event => { if (event.ctrlKey && event.key === 'Enter') { event.preventDefault(); execute.click(); } };
  ui.toolbar.append(db,execute);
}

function cronEditor(tab,refresh) {
  documentEditor(tab,{name:'crontab',title:'crontab · '+target(tab),config:true,
    load:async signal => {
      const {text} = await remote(tab,{action:'linuxCron'},signal);
      if (/not found|permission denied|not allowed/i.test(text)) throw 'denied';
      const hash = await crypto.subtle.digest('SHA-256',new TextEncoder().encode(text.replace(/\n+$/,'')));
      const revision = [...new Uint8Array(hash)].map(v => v.toString(16).padStart(2,'0')).join('');
      return {text:text.startsWith('no crontab for ') ? '' : text,revision};
    },
    write:async (value,file) => {
      await approveProduction(tab);
      await remote(tab,{action:'linuxSaveCron',revision:file.revision,value});
      refresh();
      const hash = await crypto.subtle.digest('SHA-256',new TextEncoder().encode(value.replace(/\n+$/,'')));
      return {text:value,revision:[...new Uint8Array(hash)].map(v => v.toString(16).padStart(2,'0')).join('')};
    }});
}

async function nginxEditor(tab,refresh) {
  const name = '/etc/nginx/nginx.conf';
  if (!await confirmAction('sudoEdit',target(tab)+' · '+name+' · nginx -t','continue')) return;
  documentEditor(tab,{name:'nginx.conf',title:name+' · nginx -t',config:true,
    load:async signal => JSON.parse((await remote(tab,{action:'sudoRead',name},signal)).text),
    write:async (value,file) => {
      await approveProduction(tab);
      const {text} = await remote(tab,{action:'sudoWrite',name,value,revision:file.revision});
      refresh();
      return JSON.parse(text);
    }});
}
