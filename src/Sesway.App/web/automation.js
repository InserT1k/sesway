import { el,input,modal,button,icon,t,state,call,preference,remember,notify,confirmAction } from './ui.js';
import { sessions } from './sessions.js';
import { sheet,task,target,choice,remote,approveProduction,emptyList } from './workbench.js';
import { compose } from './editor.js';

const L = (uk,en) => state.language === 'uk' ? uk : en;
const row = (...children) => el('div','row',...children);
const label = (name,field) => el('label','',name,field);
const keyOf = p => [p.id,p.host,p.user,p.port,p.via].join('|');
const same = (a,b) => a.kind === b.kind && a.bind === b.bind && a.host === b.host && a.port === b.port;
const summary = r => r.kind+' · 127.0.0.1:'+r.bind+(r.kind === 'socks' ? '' : ' → '+r.host+':'+r.port);
const change = (tab,action,route) => call('tunnel',{id:tab.id,profileId:tab.profile.id,action,route});

export async function autoRoutes(tab) {
  if (!tab.profile.id || tab.profile.legacy || tab.profile.rdp || tab.profile.vnc || tab.profile.wsl || tab.profile.powerShell) return;
  for (const item of preference('tunnels').filter(item => item.key === keyOf(tab.profile))) {
    try { await change(tab,'start',item); }
    catch (e) { notify(t('tunnels')+' · '+summary(item)+' · '+t(e)); }
  }
}
// One route form: the kind switch, then the two ends of the route in reading order
// (where it listens → where it leads), a live preview of the route and one button.
export function tunnels(tab) {
  const ui = sheet(tab,'tunnels','Cable');
  const perform = task(ui);
  const kinds = [['local','Local'],['remote','Remote'],['socks','SOCKS5']];
  let kind = 'local';
  const switcher = el('div','kindSwitch');
  switcher.setAttribute('role','group');
  switcher.setAttribute('aria-label',t('tunnelKind'));
  const bind = input('tunnelPort','15432','number');
  const host = input('tunnelHost','127.0.0.1');
  const port = input('tunnelPort','5432','number');
  for (const field of [bind,port]) { field.min = 1; field.max = 65535; }
  bind.min = 1024;
  const auto = input('autoRoutes','','checkbox');
  auto.disabled = !tab.profile.id;
  const bindLabel = el('span');
  const targetLabel = el('span');
  const listen = el('label','',bindLabel,bind);
  const destination = el('label','',targetLabel,host);
  const destinationPort = el('label','',t('tunnelPort'),port);
  const arrow = el('span','tunnelArrow',icon('ArrowRight'));
  const colon = el('span','tunnelColon',':');
  const preview = el('span','tunnelPreview grow cut');
  const open = button('startTunnel',() => start(route(),auto.checked),'Play','primary');
  for (const [value,name] of kinds) {
    const b = el('button','',name);
    b.type = 'button';
    b.dataset.kind = value;
    b.title = t('tunnelHint.'+value);
    b.onclick = () => { kind = value; update(); };
    switcher.append(b);
  }
  const path = r => '127.0.0.1:'+r.bind+(r.kind === 'socks' ? '' : ' → '+(r.host || '…')+':'+(r.port || '…'));
  const route = () => ({kind,bind:+bind.value,host:host.value.trim(),port:kind === 'socks' ? 1 : +port.value});
  function update() {
    for (const b of switcher.children) {
      b.classList.toggle('chosen',b.dataset.kind === kind);
      b.setAttribute('aria-pressed',b.dataset.kind === kind);
    }
    bindLabel.textContent = t(kind === 'remote' ? 'tunnelServerPort' : 'tunnelLocalPort');
    targetLabel.textContent = t(kind === 'remote' ? 'tunnelLocalHost' : 'tunnelServerHost');
    host.disabled = kind !== 'local';
    if (host.disabled) host.value = '127.0.0.1';
    arrow.hidden = colon.hidden = destination.hidden = destinationPort.hidden = kind === 'socks';
    const r = route();
    preview.replaceChildren(t('tunnelHint.'+kind)+':  ',el('span','mono',path(r)));
    preview.title = preview.textContent;
  }
  host.oninput = bind.oninput = port.oninput = update;
  const form = el('div','tunnelForm',listen,arrow,destination,colon,destinationPort);
  ui.toolbar.classList.add('tunnelTools');
  ui.toolbar.append(switcher,form,el('div','row tunnelActions',preview,el('label','row',auto,t('autoRoutes')),open));
  update();
  const list = el('div','serviceList');
  const key = keyOf(tab.profile);
  const warning = L('Loopback-порт на ПК доступний іншим програмам цього ПК. Для Remote перевірте GatewayPorts no на сервері. Автозапуск спрацьовує при кожному вході, зокрема після повторного з’єднання.',
    'Other local programs can reach loopback ports. For Remote check GatewayPorts no on the server. Auto-start runs on every login, including reconnects.');
  const heading = el('div','row listHeading',el('span','grow',t('tunnelList')),button('refresh',load,'RefreshCw','icon'));
  ui.content.append(heading,list);
  async function start(route,save) {
    if (!await confirmAction('startTunnel',target(tab)+'\n'+summary(route)+'\n'+warning,'continue')) return;
    await perform(async () => {
      await approveProduction(tab);
      await change(tab,'start',route);
      const all = preference('tunnels');
      if (save && !all.some(r => r.key === key && same(r,route))) await remember('tunnels',[...all,{...route,key}]);
      await draw();
    },true);
  }
  const loadRoutes = () => preference('tunnels').filter(r => r.key === key);
  async function draw(active) {
    active ??= await change(tab,'list');
    list.replaceChildren();
    const saved = loadRoutes();
    for (const r of [...active,...saved.filter(r => !active.some(a => same(a,r)))]) {
      const running = active.some(a => same(a,r));
      const remembered = saved.some(a => same(a,r));
      const state = running ? L('Працює','Running') : L('Зупинено','Stopped');
      const item = el('div','serviceRow',el('span','glyph',icon(running ? 'Cable' : 'Unplug')),
        el('div','grow',el('strong','mono',path(r)),
          el('small','',[kinds.find(k => k[0] === r.kind)?.[1],state,remembered ? t('autoRoutes') : ''].filter(Boolean).join('  ·  '))));
      item.classList.toggle('running',running);
      item.append(running ? button('close',() => perform(async () => {
        await change(tab,'stop',r); await draw();
      },true),'Square','icon') : button('startTunnel',() => start(r,false),'Play','icon'));
      if (remembered) item.append(button('forgetRoute',async () => {
        if (!await confirmAction('forgetRoute',summary(r),'remove')) return;
        await remember('tunnels',preference('tunnels').filter(a => a.key !== key || !same(a,r))); load();
      },'Trash2','icon'));
      list.append(item);
    }
    heading.hidden = !list.children.length;
    if (!list.children.length) list.append(emptyList('Cable',t('tunnelEmpty'),t('tunnelEmptyHint')));
  }
  function load() { perform(() => draw()); }
  window.addEventListener('session',({detail}) => { if (detail.kind === 'portsClosed') draw([]).catch(() => {}); },{signal:ui.signal});
  load();
}

// Bind each value once outside the user's script. Template quotes cannot turn
// a substituted value into shell source, even inside a command substitution.
export function bindArguments(body,values) {
  const variables = new Map();
  const bindings = [];
  for (const [name,value] of values) {
    const id = 'hd_arg_'+variables.size;
    variables.set(name,id);
    bindings.push(id+"='"+value.replaceAll("'","'\"'\"'")+"'");
  }
  if (!variables.size) return body;
  return '(\n'+bindings.join('\n')+'\n'+
    body.replace(/\{\{([A-Za-z_][A-Za-z0-9_]*)\}\}/g,(_,key) => '"$'+variables.get(key)+'"')+'\n)';
}

export function snippets(tab) {
  const ui = sheet(tab,'snippets','BookOpen');
  const query = input('searchSnippets');
  query.className = 'grow';
  const mode = choice('snippets',[['all',t('snippets')],['star','★ '+t('favorite')],['history',t('commandHistory')]]);
  const list = el('div','serviceList');
  const scope = keyOf(tab.profile);
  ui.content.append(list);
  ui.toolbar.append(mode,query,button('newSnippet',() => edit(),'Plus','primary'));
  async function edit(original) {
    const name = input('name',original?.name);
    const category = input('category',original?.category);
    const favorite = input('favorite','','checkbox');
    favorite.checked = !!original?.favorite;
    const script = el('textarea','mono');
    script.rows = 9;
    script.maxLength = 64000;
    script.value = original?.script || '';
    name.required = script.required = true;
    script.placeholder = 'systemctl status {{service}}';
    script.setAttribute('aria-label',L('Команда','Command'));
    await modal(original ? 'snippets' : 'newSnippet',[el('div','settingsPair',label(t('name'),name),label(t('category'),category)),
      el('label','',L('Команда','Command'),script),el('small','hint',t('variableHint')),el('label','row',favorite,'★ '+t('favorite'))],
      [['cancel',''],['save','yes','primary']],name,async () => {
        if (!name.value.trim() || !script.value.trim()) return false;
        const item = {id:original?.id || crypto.randomUUID(),name:name.value.trim(),category:category.value.trim(),
          favorite:favorite.checked,script:script.value};
        await remember('commands',[item,...preference('commands').filter(c => c.id !== item.id)]);
        draw();
        return true;
      });
  }
  async function execute(c,multi) {
    let body = c.script;
    const fields = new Map([...body.matchAll(/\{\{([A-Za-z_][A-Za-z0-9_]*)\}\}/g)].map(m => [m[1],input(m[1])]));
    if (fields.size && !await modal('snippets',[...fields].map(([k,v]) => label(k,v)),[['cancel',''],['continue','go','primary']])) return;
    body = bindArguments(body,[...fields].map(([k,v]) => [k,v.value]));
    if (!multi) return compose(tab,body,async () => {
      try {
        await remember('history',[{scope,id:c.id,at:Date.now()},...preference('history')].slice(0,500));
        draw();
      } catch(e) { notify(e); }
    });
    const picks = sessions().filter(s => s.term && !s.profile.powerShell && s.status === 'connected').map(s => {
      const box = input('runMany','','checkbox'); box.checked = s === tab;
      return {s,box};
    });
    const answer = await modal('runMany',[el('pre','',body),...picks.map(({s,box}) => el('label','row',box,target(s)))],
      [['cancel',''],['execute','go','danger']]);
    if (!answer) return;
    const targets = picks.filter(p => p.box.checked).map(p => p.s);
    if (!targets.length) return;
    try { for (const s of targets) await approveProduction(s); } catch { return; }
    const view = sheet(null,'runMany','SquareTerminal',c.name);
    const results = el('div','resourceBody');
    view.content.append(results);
    const queue = [...targets];
    const events = [];
    async function worker() {
      while (queue.length && !view.signal.aborted) {
        const s = queue.shift();
        const out = el('pre','',t('busy'));
        results.append(el('strong','',target(s)),out);
        try {
          const result = await remote(s,{action:'script',value:body},view.signal);
          out.textContent = (result.truncated ? '…\n' : '')+(result.text || t('saved'));
          events.push({scope:keyOf(s.profile),id:c.id,at:Date.now()});
        } catch(e) { out.textContent = t(e); out.className = 'error'; }
      }
    }
    await Promise.all([worker(),worker(),worker()]);
    // Retain references only. Neither scripts, substitutions nor their output enter history.
    if (events.length) await remember('history',[...events,...preference('history')].slice(0,500));
    draw();
  }
  function draw() {
    list.replaceChildren();
    const items = preference('commands');
    const history = mode.value === 'history';
    const rows = history ? preference('history').filter(h => h.scope === scope).map(h => ({...items.find(c => c.id === h.id),at:h.at})) :
      items.sort((a,b) => Number(b.favorite)-Number(a.favorite) || a.category.localeCompare(b.category));
    for (const c of rows) {
      if (!c.id || mode.value === 'star' && !c.favorite || !(c.category+' '+c.name).toLowerCase().includes(query.value.toLowerCase())) continue;
      const info = el('div','grow',el('strong','',(c.favorite ? '★ ' : '')+c.name),
        el('small','',c.category+(history ? ' · '+new Date(c.at).toLocaleString(state.language) : '')));
      const item = el('div','serviceRow',info,button('compose',() => execute(c,false),'CodeXml'),
        button('runMany',() => execute(c,true),'Play','primary'));
      if (!history) item.append(button('edit',() => edit(c),'Pencil','icon'),button('remove',async () => {
        if (!await confirmAction('remove',c.name,'remove')) return;
        await remember('commands',items.filter(i => i.id !== c.id)); draw();
      },'Trash2','icon'));
      list.append(item);
    }
    if (!list.childElementCount) list.append(history || items.length ? el('p','hint',t('nothing')) :
      emptyList('BookOpen',t('noSnippets'),t('noSnippetsHint')));
  }
  query.oninput = mode.onchange = draw;
  draw();
}
