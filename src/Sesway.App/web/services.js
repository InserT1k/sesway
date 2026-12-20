import { call,el,input,icon,button,t,confirmAction,modal } from './ui.js';
import { approveProduction,sheet,choice,remote,task,target } from './workbench.js';
import { openConfig } from './files.js';
import { compose,documentEditor } from './editor.js';
import { logs } from './liveLogs.js';

const lines = text => text.trimEnd().split(/\r?\n/).filter(Boolean);
const jsonRows = text => lines(text).map(row => JSON.parse(row));
const badge = (value,style = '') => el('span','flag '+style,value);
// Row actions are icon buttons with a tooltip and an accessible name, so a row stays one line high.
const action = (name,run,glyph,style = '') => button(name,run,glyph,'mini icon '+style);
const time = stamp => stamp ? new Date(stamp).toLocaleString(document.documentElement.lang) : '';
function options(field,items,selected) {
  field.replaceChildren(...items.map(value => new Option(value,value)));
  if (items.includes(selected)) field.value = selected;
  field.disabled = items.length === 0;
}
function row(name,detail,flag,actions = [],glyph = 'Box') {
  const heading = el('strong','cut',name);
  heading.title = name;
  return el('div','serviceRow',el('span','glyph',icon(glyph)),el('div','grow',heading,el('small','mono',detail)),
    flag,el('div','serviceActions',...actions));
}

function collection(ui,placeholder) {
  const query = input(placeholder);
  query.className = 'grow';
  const list = el('div','serviceList');
  const counter = el('strong');
  const more = button('showMore',() => { limit += 80; render(); },'ChevronDown');
  let items = [],limit = 80;
  ui.content.append(list);
  ui.bottom.append(counter,el('span','grow'),el('span','hint',t(ui.wsl ? 'wslRights' : 'sessionRights')));
  function render() {
    const q = query.value.toLowerCase().trim();
    const filtered = items.filter(item => !q || item.text.toLowerCase().includes(q));
    counter.textContent = filtered.length+' / '+items.length;
    list.replaceChildren(...filtered.slice(0,limit).map(item => item.view()));
    if (!filtered.length) list.append(el('p','hint',t(items.length ? 'nothing' : 'noResources')));
    if (filtered.length > limit) list.append(more);
  }
  query.oninput = () => { limit = 80; render(); };
  return { query,show(next) { items = next; limit = 80; render(); list.scrollTop = 0; },
    clear() { items = []; list.replaceChildren(); counter.textContent = ''; } };
}

async function chooseValue(title,label,field) {
  const ok = await modal(title,[el('p','mono',label),field],[['cancel',''],['continue','ok','primary']],field,() => field.reportValidity());
  return ok ? field.value : null;
}

function control(tab,ui,perform,refresh) {
  return async function change(request,label) {
    const detail = [target(tab),request.context,request.namespace,request.kind,label,request.value].filter(Boolean).join('\n');
    if (!await confirmAction(request.action,detail+'\n\n'+t('impact'),'execute')) return;
    let done = false;
    await perform(async signal => {
      await remote(tab,request,signal);
      done = true;
    },true);
    if (done) refresh();
  };
}

function shell(tab,context,command) {
  if (!/^[A-Za-z0-9_./:@+-]{1,256}$/.test(context) || !/^[A-Za-z0-9_./:@=+ -]+$/.test(command)) return;
  compose(tab,command);
}

function inventory(tab,context) {
  const ui = sheet(tab,'dockerInventory','Boxes',context);
  const perform = task(ui);
  const kind = choice('dockerInventory',[['images','Images'],['volumes','Volumes'],['networks','Networks'],['disk','Disk'],['compose','Compose']]);
  const data = collection(ui,'filterResources');
  // Docker prints a table: an upper-case header, then columns padded with spaces. Show it as one.
  const head = el('div','inventoryRow inventoryHead');
  ui.content.prepend(head);
  ui.toolbar.append(kind,data.query,button('refresh',load,'RefreshCw'));
  const cells = line => line.trim().split(/\s{2,}/);
  function load() {
    data.clear();
    head.replaceChildren();
    perform(async signal => {
      const result = await remote(tab,{action:'dockerInventory',context,kind:kind.value},signal);
      if (signal.aborted) return;
      const rows = lines(result.text);
      const header = rows.length && /^[A-Z][A-Z0-9 ()/_-]*$/.test(rows[0].trim()) ? cells(rows.shift()) : [];
      const width = Math.max(header.length,...rows.map(r => cells(r).length),1);
      for (const node of [head,ui.content]) node.style.setProperty('--columns',width);
      head.replaceChildren(...header.map(name => el('span','cut',name)));
      data.show(rows.map(line => ({text:line,view:() => el('div','serviceRow inventoryRow mono',...cells(line).map(value => {
        const cell = el('span','cut',value);
        cell.title = value;
        return cell;
      }))})));
    });
  }
  kind.onchange = load;
  load();
}

export function docker(tab) {
  const ui = sheet(tab,'Docker','Boxes');
  const perform = task(ui);
  const context = choice('context',[]);
  const data = collection(ui,'filterResources');
  const stats = button('dockerStats',() => { showStats = !showStats; stats.classList.toggle('chosen',showStats); refresh(); },'Activity');
  let showStats = false;
  const change = control(tab,ui,perform,refresh);
  ui.toolbar.append(context,data.query,stats,button('refresh',() => refresh(true),'RefreshCw','icon'),
    button('dockerInventory',() => inventory(tab,context.value),'Layers'),button('Compose',() => project(tab,context.value),'FileStack'),
    button('dockerManage',() => manageDocker(tab,context.value),'Wrench'));
  context.onchange = () => refresh();
  function refresh(reset = false) {
    data.clear();
    return perform(async signal => {
      const ask = async action => (await remote(tab,{ action,context:context.value },signal)).text;
      if (reset || !context.value) {
        const contexts = jsonRows(await ask('dockerContexts'));
        if (signal.aborted) return;
        options(context,contexts.map(c => c.Name),context.value || contexts.find(c => c.Current === true || c.Current === '*')?.Name);
        if (!context.value) throw 'noContexts';
      }
      const selected = context.value;
      const result = lines(await ask('dockerList'));
      if (signal.aborted) return;
      const usage = showStats ? jsonRows(await ask('dockerStats')) : [];
      if (signal.aborted) return;
      data.show(result.map(line => {
        const [id,name,image,state,status,ports] = line.split('\t');
        const running = state === 'running', paused = state === 'paused';
        const request = { context:selected,name:id };
        const metrics = usage.find(item => item.ID && id.startsWith(item.ID));
        const detail = [image,status,ports,metrics && 'CPU '+metrics.CPUPerc+' · RAM '+metrics.MemUsage].filter(Boolean).join('  ·  ');
        const label = name+' · '+id.slice(0,12);
        const run = (key,glyph,style) => action(key,() => change({ ...request,action:key },label),glyph,style);
        return { text:name+' '+id+' '+detail,view:() => row(name,detail,
          badge(state,running ? 'accent' : paused ? 'warning' : 'error'),[
            ...(running ? [action('dockerCharts',() => charts(tab,selected,id,name),'ChartLine')] : []),
            action('liveLogs',() => logs(tab,selected+' / '+name,{ ...request,action:'dockerLogs' }),'ScrollText'),
            ...(running && /^[a-f0-9]{64}$/.test(id) && /^[A-Za-z0-9_./:@+-]+$/.test(selected) ?
              [action('compose',() => shell(tab,selected,'docker --context='+selected+' exec -it '+id+' /bin/sh'),'Terminal')] : []),
            ...(running ? [run('dockerRestart','RotateCw'),run('dockerPause','Pause'),run('dockerStop','Square','error')] :
              [paused ? run('dockerResume','Play') : run('dockerStart','Play')]),
            action('dockerPolicy',async () => {
              const value = await chooseValue('dockerPolicy',label,choice('dockerPolicy',['no','unless-stopped','always','on-failure'].map(v => [v,v])));
              if (value) await change({ ...request,action:'dockerPolicy',value },label);
            },'Settings2')
          ]) };
      }));
    });
  }
  refresh();
}

async function chooseKey(tab,scope,name,perform) {
  await perform(async signal => {
    const obj = JSON.parse((await remote(tab,{ ...scope,action:'config',name },signal)).text);
    if (signal.aborted) return;
    if (obj.immutable) throw 'immutable';
    const keys = Object.keys(obj.data ?? {}).sort();
    if (!keys.length) throw 'emptyConfigKeys';
    const key = await chooseValue('editKey',name,choice('editKey',keys.map(k => [k,k])));
    if (key && !signal.aborted) configEditor(tab,scope,name,key);
  });
}

function configEditor(tab,scope,name,key) {
  const title = [scope.context,scope.namespace,'ConfigMap',name,key].filter(Boolean).join(' / ');
  const load = async signal => {
    const obj = JSON.parse((await remote(tab,{ ...scope,action:'config',name },signal)).text);
    if (obj.immutable) throw 'immutable';
    const fields = obj.data ?? {};
    if (key && !Object.hasOwn(fields,key)) throw 'remoteChanged';
    return { text:key ? fields[key] : JSON.stringify(fields,null,2),fields,revision:obj.metadata.resourceVersion };
  };
  documentEditor(tab,{ title,name:key || 'data.json',config:true,load,
    write:async (value,snapshot) => {
      let fields;
      if (key) value = JSON.stringify({ ...snapshot.fields,[key]:value });
      try { fields = JSON.parse(value); } catch { throw 'jsonError'; }
      if (!fields || Array.isArray(fields) || typeof fields !== 'object' ||
          Object.entries(fields).some(([k,v]) => !/^[-._a-zA-Z0-9]{1,253}$/.test(k) || typeof v !== 'string')) throw 'jsonError';
      await remote(tab,{ ...scope,action:'patch',name,value,revision:snapshot.revision });
      const next = await load();
      const actual = next.fields;
      if (Object.keys(actual).length !== Object.keys(fields).length || Object.entries(fields).some(([k,v]) => actual[k] !== v))
        throw 'remoteChanged';
      return next;
    }
  });
}

export function kube(tab) {
  const ui = sheet(tab,'Kubernetes','Network');
  const perform = task(ui);
  const context = choice('context',[]);
  const namespace = choice('namespace',[]);
  let kubeconfig = '';
  const config = button('KUBECONFIG',async () => {
    const field = input('/home/user/.kube/config',kubeconfig);
    field.pattern = '/[a-zA-Z0-9_.\\/\\-]+';
    const path = await chooseValue('KUBECONFIG',t('trustedConfig'),field);
    if (path == null) return;
    kubeconfig = path;
    config.classList.toggle('chosen',!!path);
    config.title = path || 'KUBECONFIG';
    context.replaceChildren();
    namespace.replaceChildren();
    refresh(true);
  },'FileCog','icon');
  const extras = ['ingresses','nodes','pvc','cronjobs','jobs','replicasets','helm'];
  const kind = choice('resourceKind',['pods','deployments','statefulsets','daemonsets','services','configmaps','events',...extras.map(s => [s,s === 'helm' ? 'Helm' : s])]);
  const data = collection(ui,'filterResources');
  const change = control(tab,ui,perform,refresh);
  const warnings = input('warningsOnly','','checkbox');
  const warningFilter = el('label','row',warnings,t('warningsOnly'));
  const specific = input('manualNamespace');
  const manual = button('setNamespace',async () => {
    specific.value = namespace.value;
    specific.pattern = '[a-z0-9][a-z0-9\\-]*';
    specific.required = true;
    const value = await chooseValue('setNamespace',context.value,specific);
    if (!value) return;
    if (![...namespace.options].some(o => o.value === value)) namespace.add(new Option(value,value));
    namespace.disabled = false;
    namespace.value = value;
    refresh();
  },'Pencil','icon');
  ui.toolbar.append(context,namespace,manual,kind,data.query,warningFilter,button('refresh',() => refresh(true),'RefreshCw','icon'));
  ui.toolbar.append(config,button('clusterTree',() => resourceTree(tab,context.value,kubeconfig,(ns,type) => {
    if (![...namespace.options].some(o => o.value === ns)) namespace.add(new Option(ns,ns));
    namespace.value = ns;
    kind.value = type;
    kind.onchange();
  }),'ListTree','icon'),button('groupLogs',async () => {
    const field = input('app=web');
    const value = await chooseValue('groupLogs','label=value',field);
    if (value) logs(tab,value,{action:'groupLogs',context:context.value,namespace:namespace.value,kubeconfig,value});
  },'Logs','icon'));
  context.onchange = () => { namespace.replaceChildren(); refresh(); };
  namespace.onchange = warnings.onchange = () => refresh();
  kind.onchange = () => { data.query.value = ''; refresh(); };
  function events(name) { kind.value = 'events'; data.query.value = name; warnings.checked = false; refresh(); }
  function refresh(reset = false) {
    data.clear();
    warningFilter.hidden = kind.value !== 'events';
    return perform(async signal => {
      if (reset || !context.value) {
        const [all,current] = (await remote(tab,{ action:'contexts',kubeconfig },signal)).text.trim().split(/\r?\n\r?\n/);
        if (signal.aborted) return;
        options(context,lines(all),context.value || current);
        if (!context.value) throw 'noContexts';
      }
      if (reset || !namespace.value) {
        try {
          const result = await remote(tab,{ action:'namespaces',context:context.value,kubeconfig },signal);
          if (signal.aborted) return;
          options(namespace,lines(result.text),namespace.value || 'default');
        } catch (e) {
          if (e !== 'denied') throw e;
          options(namespace,[namespace.value || 'default']);
        }
        if (!namespace.value) throw 'manualNamespace';
      }
      const scope = { context:context.value,namespace:namespace.value,kind:kind.value,kubeconfig };
      const response = await remote(tab,{ ...scope,action:'resources' },signal);
      if (signal.aborted) return;
      if (extras.includes(scope.kind)) {
        data.show(lines(response.text).map(line => ({text:line,view:() => el('div','serviceRow mono',line)})));
        return;
      }
      if (scope.kind === 'configmaps') {
        data.show(lines(response.text).map(item => {
          const name = item.split('/').pop();
          return { text:name,view:() => row(name,scope.namespace,badge('ConfigMap'),[
            action('editKey',() => chooseKey(tab,scope,name,perform),'Pencil'),
            action('editConfig',() => configEditor(tab,scope,name),'FileCode2'),
            action('events',() => events(name),'CalendarClock')
          ],'FileCog') };
        }));
        return;
      }
      const resources = JSON.parse(response.text).items;
      if (scope.kind === 'events') {
        const stamp = e => e.lastTimestamp || e.eventTime || e.series?.lastObservedTime || e.metadata.creationTimestamp;
        resources.sort((a,b) => (stamp(b) || '').localeCompare(stamp(a) || ''));
        data.show(resources.filter(e => !warnings.checked || e.type === 'Warning').map(e => {
          const name = [e.involvedObject?.name || e.regarding?.name,e.reason].join(' · ');
          const detail = [time(stamp(e)),e.message || e.note,'×'+(e.count || e.series?.count || 1)].join('   ');
          return { text:name+' '+detail,view:() => row(name,detail,badge(e.type,e.type === 'Warning' ? 'warning' : 'accent'),[],'History') };
        }));
        return;
      }
      data.show(resources.map(item => {
        const { metadata,spec,status = {} } = item;
        const name = metadata.name;
        const detail = [time(metadata.creationTimestamp)];
        const request = { ...scope,name };
        const actions = [action('events',() => events(name),'CalendarClock')];
        let state,ok;
        if (scope.kind === 'pods') {
          const containers = [...(spec.initContainers ?? []),...spec.containers];
          const statuses = status.containerStatuses ?? [];
          state = statuses.find(c => c.state?.waiting)?.state.waiting.reason || status.phase;
          ok = status.phase === 'Succeeded' || status.conditions?.some(c => c.type === 'Ready' && c.status === 'True');
          detail.push(spec.nodeName,status.podIP,t('restarts')+' '+statuses.reduce((sum,c) => sum+c.restartCount,0));
          async function showLog(previous) {
            const names = containers.map(c => [c.name,c.name]);
            const container = names.length === 1 ? names[0][0] : await chooseValue('container',name,choice('container',names));
            if (container) logs(tab,[scope.context,scope.namespace,name,container].join(' / '),
              { ...request,container,action:previous ? 'oldLogs' : 'podLogs' });
          }
          if (/^[A-Za-z0-9_./:@+-]+$/.test(scope.context) && /^[a-z0-9][a-z0-9.-]*$/.test(name)) {
            actions.push(action('compose',async () => {
              const names = spec.containers.map(c => [c.name,c.name]);
              const container = names.length === 1 ? names[0][0] : await chooseValue('container',name,choice('container',names));
              if (/^[a-z0-9][a-z0-9.-]*$/.test(container || ''))
                shell(tab,scope.context,kubeCommand(scope)+' exec -it '+name+' -c '+container+' -- /bin/sh');
            },'Terminal'));
          }
          actions.push(action('Port Forward',async () => {
            if (!tab.profile.wsl && !tab.profile.legacy) {
              const suggested = spec.containers.flatMap(c => c.ports || []).find(p => !p.protocol || p.protocol === 'TCP');
              const port = input('port',String(suggested?.containerPort || 80),'number');
              port.min = 1; port.max = 65535; port.required = true;
              const value = await chooseValue('Port Forward',[scope.context,scope.namespace,name,t('podPortHint')].join(' · '),port);
              if (!value) return;
              return perform(async signal => {
                await approveProduction(tab);
                if (signal.aborted) return;
                const requestId = crypto.randomUUID();
                const stop = () => call('stopTool',{id:tab.id,requestId}).catch(() => {});
                signal.addEventListener('abort',stop,{once:true});
                try {
                  const route = await call('podForward',{id:tab.id,requestId,request:{...request,action:'podForward',value}});
                  const close = () => call('tunnel',{id:tab.id,action:'stop',route});
                  if (signal.aborted) { await close(); return; }
                  return () => ui.message('127.0.0.1:'+route.bind+' → '+name+':'+value+' · '+t('tunnels'),'accent',
                    button('close',async () => { try { await close(); ui.message(); } catch(e) { ui.message(t(e),'error'); } },'Square'));
                } finally { signal.removeEventListener('abort',stop); }
              });
            }
            const field = input('8080:80','8080:80');
            const ports = await chooseValue('Port Forward',name,field);
            if (!ports || !/^\d{1,5}:\d{1,5}$/.test(ports) || ports.split(':').some(n => +n < 1 || +n > 65535)) return;
            shell(tab,scope.context,kubeCommand(scope)+' port-forward --address=127.0.0.1 pod/'+name+' '+ports);
          },'Cable'));
          actions.unshift(action('liveLogs',() => showLog(false),'ScrollText'),action('oldLogs',() => showLog(true),'FileClock'));
        } else if (scope.kind === 'services') {
          state = spec.type;
          ok = true;
          detail.push(spec.clusterIP,spec.ports?.map(p => p.port+'/'+p.protocol).join(', '));
        } else {
          const desired = spec.replicas ?? status.desiredNumberScheduled ?? 0;
          const ready = status.readyReplicas ?? status.numberReady ?? 0;
          state = ready+'/'+desired;
          ok = ready === desired;
          detail.push(spec.template.spec.containers.map(c => c.image).join(', '));
          actions.push(action('YAML',() => manifest(tab,request,refresh),'FileCode2'));
          actions.push(action('rollback',async () => {
            const field = input('revision','','number');
            field.min = 1;
            const value = await chooseValue('rollback',name,field);
            if (value) await change({...request,action:'rollback',value},name);
          },'Undo2'));
          actions.push(action('rolloutHistory',() => {
            const view = sheet(tab,'rolloutHistory','History',name);
            task(view)(async signal => {
              const result = await remote(tab,{...request,action:'history'},signal);
              view.content.append(el('div','resourceBody',el('pre','',result.text || t('nothing'))));
            });
          },'History'));
          actions.unshift(action('rollout',() => change({ ...request,action:'rollout' },name),'RotateCw'));
          if (scope.kind !== 'daemonsets') actions.unshift(action('scale',async () => {
            const amount = input('replicas',desired,'number');
            amount.required = true;
            amount.min = 0;
            amount.max = 9999;
            const value = await chooseValue('replicas',name,amount);
            if (value !== null && Number(value) !== desired)
              await change({ ...request,action:'scale',value,revision:metadata.resourceVersion },name);
          },'Scaling'));
        }
        const description = detail.filter(Boolean).join('  ·  ');
        return { text:name+' '+description+' '+state,view:() => row(name,description,badge(state,ok ? 'accent' : 'warning'),actions,'Hexagon') };
      }));
    });
  }
  refresh();
}

function operationPanel(tab,title,context,fields,make) {
  const ui = sheet(tab,title,'Boxes',context);
  const perform = task(ui);
  const out = el('pre');
  ui.content.append(el('div','resourceBody',el('p','hint',t('operationHint')),out));
  const run = button('execute',async () => {
    const request = make();
    const detail = [target(tab),context,request.kind,request.name,request.value].join('\n');
    const write = !['ps','logs','validate'].includes(request.value);
    if (write && !await confirmAction(title,detail+'\n'+t('impact'),'execute')) return;
    await perform(async signal => {
      out.textContent = '';
      const result = await remote(tab,{...request,context},signal);
      if (!signal.aborted) out.textContent = (result.truncated ? '…\n' : '')+(result.text || 'OK');
    },write);
  },'Play','primary');
  ui.toolbar.append(...fields,run);
  return ui;
}

function project(tab,context) {
  const path = input('path',tab.path?.startsWith('/') ? tab.path : '');
  path.className = 'grow';
  const action = choice('Compose',['ps','validate','logs','pull','build','up','start','stop','restart','down'].map(v => [v,v]));
  const ui = operationPanel(tab,'Compose',context,[path,action],() => ({action:'dockerProject',name:path.value.trim(),value:action.value}));
  if (tab.files) for (const name of ['compose.yaml','.env']) ui.bottom.append(button(name,async () => {
    try {
      if (!path.value.startsWith('/')) throw 'invalid';
      await openConfig(tab,path.value.trim(),name);
    } catch(e) { ui.message(t(e)); }
  },'Pencil'));
}

function manageDocker(tab,context) {
  const resource = choice('resourceKind',['image','network','volume','container'].map(v => [v,v]));
  const name = input('name');
  const verb = choice('dockerManage',[]);
  resource.onchange = () => {
    const actions = resource.value === 'container' ? ['prune'] : [resource.value === 'image' ? 'pull' : 'create','rm','prune'];
    verb.replaceChildren(...actions.map(v => new Option(v,v)));
    verb.onchange();
  };
  verb.onchange = () => { name.disabled = verb.value === 'prune'; };
  resource.onchange();
  operationPanel(tab,'dockerManage',context,[resource,verb,name],() => ({
    action:'dockerManage',kind:resource.value,name:name.disabled ? '' : name.value.trim(),value:verb.value
  }));
}

function charts(tab,context,id,name) {
  const view = sheet(tab,'dockerCharts','ChartLine',name);
  const perform = task(view);
  const cpu = el('div','trend'),ram = el('div','trend');
  const labels = el('strong');
  view.content.append(el('div','resourceBody',labels,'CPU',cpu,'RAM',ram));
  let timer;
  function poll() {
    clearTimeout(timer);
    perform(async signal => {
      const result = await remote(tab,{action:'dockerStats',context},signal);
      if (signal.aborted) return;
      const item = jsonRows(result.text).find(s => s.ID && id.startsWith(s.ID));
      if (!item) throw 'resourceGone';
      labels.textContent = [item.CPUPerc,item.MemUsage,item.MemPerc].join(' · ');
      for (const [graph,value] of [[cpu,item.CPUPerc],[ram,item.MemPerc]]) {
        const usage = parseFloat(value);
        if (!Number.isFinite(usage)) continue;
        const bar = el('i',usage >= 95 ? 'error' : usage >= 80 ? 'warning' : 'accent');
        bar.style.height = Math.max(2,Math.min(100,usage))+'%';
        bar.title = new Date().toLocaleTimeString(document.documentElement.lang)+' · '+value;
        graph.append(bar);
        if (graph.childElementCount > 90) graph.firstChild.remove();
      }
      timer = setTimeout(poll,5000);
    });
  }
  view.signal.addEventListener('abort',() => clearTimeout(timer));
  poll();
}

function kubeCommand(scope) {
  return 'kubectl '+(scope.kubeconfig ? '--kubeconfig='+scope.kubeconfig+' ' : '')+'--context='+scope.context+' -n '+scope.namespace;
}

function manifest(tab,request,refresh) {
  const read = async signal => {
    const {text} = await remote(tab,{...request,action:'manifest'},signal);
    const item = jsyaml.load(text,{schema:jsyaml.JSON_SCHEMA});
    return {text,revision:item.metadata.resourceVersion,kind:item.kind,uid:item.metadata.uid,version:item.apiVersion};
  };
  documentEditor(tab,{name:request.name+'.yaml',title:[request.context,request.namespace,request.name].join(' / '),
    config:true,load:read,write:async (value,original) => {
      let item;
      try { item = jsyaml.load(value,{schema:jsyaml.JSON_SCHEMA}); } catch { throw 'invalid'; }
      if (!item?.metadata || item.metadata.name !== request.name || item.metadata.namespace !== request.namespace ||
          item.metadata.uid !== original.uid || item.kind !== original.kind || item.apiVersion !== original.version ||
          item.metadata.resourceVersion !== original.revision) throw 'remoteChanged';
      await remote(tab,{...request,action:'replaceYaml',value});
      refresh();
      return read();
    }});
}

function resourceTree(tab,context,kubeconfig,select) {
  const ui = sheet(tab,'clusterTree','ListTree',context);
  const body = el('div','resourceBody');
  ui.content.append(body);
  task(ui)(async signal => {
    const names = await remote(tab,{action:'namespaces',context,kubeconfig},signal);
    body.replaceChildren();
    for (const ns of lines(names.text)) {
      const branch = el('details','',el('summary','',ns));
      for (const type of ['pods','deployments','statefulsets','daemonsets','services','configmaps','events','ingresses','cronjobs','jobs','pvc','nodes','helm'])
        branch.append(button(type,() => { ui.dismiss(); select(ns,type); },'ChevronRight'));
      body.append(branch);
    }
    if (!body.children.length) body.append(t('noResources'));
  });
}
