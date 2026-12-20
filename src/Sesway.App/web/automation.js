import { el,input,modal,button,t,state,call,preference,remember,notify,confirmAction } from './ui.js';
import { sessions } from './sessions.js';
import { sheet,task,target,choice,remote,approveProduction } from './workbench.js';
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
export function tunnels(tab) {
  const ui = sheet(tab,'tunnels','Cable');
  const perform = task(ui);
  const kind = choice('tunnels',[['local','Local'],['remote','Remote'],['socks','SOCKS5']]);
  const bind = input('port','15432','number');
  const host = input('host','127.0.0.1');
  const port = input('port','5432','number');
  const auto = input('autoRoutes','','checkbox');
  auto.disabled = !tab.profile.id;
  kind.onchange = () => {
    host.disabled = kind.value !== 'local';
    if (host.disabled) host.value = '127.0.0.1';
    port.disabled = kind.value === 'socks';
  };
  const list = el('div','serviceList');
  const key = keyOf(tab.profile);
  const warning = L('Loopback доступний іншим програмам ПК. Для Remote перевірте GatewayPorts no на сервері. Автозапуск відбувається при вході, зокрема після повторного з’єднання.',
    'Other local programs can access loopback ports. For Remote check GatewayPorts no on the server. Auto-start runs on login and reconnect.');
  ui.toolbar.append(kind,label('Bind',bind),label('Host',host),label('Port',port));
  ui.content.append(el('p','auditNote warning',warning),list);
  ui.bottom.append(row(auto,t('autoRoutes')),el('span','grow'),button('refresh',load,'RefreshCw','icon'),
    button('startTunnel',() => start({kind:kind.value,bind:+bind.value,host:host.value.trim(),port:kind.value === 'socks' ? 1 : +port.value},auto.checked),'Play','primary'));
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
  async function draw() {
    const active = await change(tab,'list');
    list.replaceChildren();
    const saved = loadRoutes();
    for (const r of [...active,...saved.filter(r => !active.some(a => same(a,r)))]) {
      const running = active.some(a => same(a,r));
      const item = el('div','serviceRow',el('strong','grow '+(running ? 'accent' : 'hint'),summary(r)));
      item.append(running ? button('close',() => perform(async () => {
        await change(tab,'stop',r); await draw();
      },true),'Square') : button('startTunnel',() => start(r,false),'Play'));
      if (saved.some(a => same(a,r))) item.append(button('forgetRoute',async () => {
        if (!await confirmAction('forgetRoute',summary(r),'remove')) return;
        await remember('tunnels',preference('tunnels').filter(a => a.key !== key || !same(a,r))); load();
      },'Trash2'));
      list.append(item);
    }
    if (!list.children.length) list.append(el('p','hint',t('noResources')));
  }
  function load() { perform(draw); }
  window.addEventListener('session',({detail}) => { if (detail.kind === 'portsClosed') list.replaceChildren(); },{signal:ui.signal});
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
    await modal('snippets',[name,category,el('label','row',favorite,'★ '+t('favorite')),script,el('small','hint',t('variableHint'))],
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
      el('div','logEmpty',el('strong','',t('noSnippets')),el('span','hint',t('noSnippetsHint'))));
  }
  query.oninput = mode.onchange = draw;
  draw();
}
