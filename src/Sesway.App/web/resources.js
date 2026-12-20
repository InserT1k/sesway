import { el,t,call,button,icon,state,input,modal,remember,preference,confirmAction } from './ui.js';
import { remote,sheet,choice,target } from './workbench.js';

const local = {};
const options = { warn:80,critical:95,seconds:10,highlight:true };
try { Object.assign(options,JSON.parse(localStorage.getItem('monitorOptions') || '{}')); } catch { }
let panel,shown;
const unit = kb => kb < 1024 ? kb.toFixed(1)+' KiB' : kb >= 1048576 ? (kb/1048576).toFixed(1)+' GiB' : Math.round(kb/1024)+' MiB';
const tone = value => value == null ? 'hint' : value >= options.critical ? 'error' : value >= options.warn ? 'warning' : 'accent';
const percent = p => p == null ? '—' : p+'%';
const ratio = (a,b) => b > 0 ? Math.min(100,Math.max(0,Math.round(100*a/b))) : null;

export function parseMetrics(text) {
  const cpus = [],disks = [],users = [],sessions = [];
  let memory,uptime,swap,load,temp,network,io;
  for (const line of text.split(/\r?\n/)) {
    const [kind,a,b,p,...name] = line.split(/\s+/);
    if (kind === 'cpu' && Number.isFinite(+a) && Number.isFinite(+b)) cpus.push([+a,+b]);
    if (kind === 'mem' && +a > 0 && +b >= 0) memory = { usage:ratio(a-b,+a),used:a-b,total:+a };
    if (kind === 'disk' && +a > 0 && +b >= 0)
      disks.push({ usage:parseInt(p),used:+b,total:+a,name:name.join(' ') });
    if (kind === 'user') users.push(line.slice(5));
    if (kind === 'session') sessions.push(line.slice(8));
    if (kind === 'swap' && +b > 0) swap = {usage:ratio(+a,+b),used:+a,total:+b};
    if (kind === 'load') load = [a,b,p].join(' ');
    if (kind === 'temp') temp = Math.max(temp || 0,+a);
    if (kind === 'network') network = [+a,+b];
    if (kind === 'io') io = [+a,+b];
    if (kind === 'up') uptime = line;
  }
  if (!users.length && sessions.length) users.push(...sessions.splice(0));
  if (cpus.length < 2 && !memory && !disks.length) throw 'metricsUnavailable';
  const total = cpus.length >= 2 ? cpus[1][0]-cpus[0][0] : 0;
  const cpu = total > 0 ? ratio(total-(cpus[1][1]-cpus[0][1]),total) : null;
  disks.sort((a,b) => b.usage-a.usage);
  return { cpu,memory,disks,users,sessions,uptime,swap,load,temp,network,io,at:new Date() };
}

function refresh(source,signal) {
  // The footer and the dashboard share one sample. Both wait for its result.
  return source.busyMetrics ??= sampleMetrics(source,signal).finally(() => { source.busyMetrics = null; });
}

async function sampleMetrics(source,signal) {
  const generation = source.started;
  try {
    const text = source === local ? await call('localResources') : (await remote(source,{ action:'metrics' },signal)).text;
    if (generation !== source.started) return;
    const sample = parseMetrics(text);
    const previous = source.metrics;
    const seconds = previous && (sample.at-previous.at)/1000;
    for (const key of ['network','io']) {
      if (sample[key] && previous?.[key] && seconds > 0) {
        sample[key+'Rate'] = sample[key].map((v,i) => v >= previous[key][i] ? unit((v-previous[key][i])/seconds/1024)+'/s' : '—').join(' / ');
      }
    }
    source.metrics = sample;
    const hot = [sample.cpu,sample.memory?.usage,sample.disks[0]?.usage].some(v => v >= options.critical);
    if (options.alerts && hot && !source.critical) call('alert',{text:target(source === local ? null : source)+' · Critical ≥ '+options.critical+'%'}).catch(() => {});
    source.critical = hot;
    source.samples ??= [];
    source.samples.push({at:Date.now(),cpu:sample.cpu,ram:sample.memory?.usage,disk:sample.disks[0]?.usage});
    if (source.samples.length > 17280) source.samples.shift();
    source.metricsError = '';
    source.trend = [...(source.trend || []),sample.cpu].slice(-60);
  } catch (err) {
    if (signal?.aborted || generation !== source.started) return;
    source.metricsError = source !== local && ['metricsUnavailable','serviceFailed','cliMissing'].includes(err)
      ? 'metricsLinux' : typeof err === 'string' ? err : 'metricsUnavailable';
    source.metrics = null;
  } finally {
    if (generation === source.started && !signal?.aborted) source.lastPoll = Date.now();
    if (shown === source && panel) draw(source);
    if (source === current) paint(source);
  }
}

let current;
const gauge = (label,usage,hint = '') => {
  const display = el('strong',tone(usage),percent(usage));
  const meter = el('span','metricBar '+tone(usage),el('i'));
  meter.firstChild.style.width = (usage || 0)+'%';
  return el('div','metricGauge',el('div','row',el('span','cut grow',label),display),meter,el('small','hint',hint));
};
const capacity = item => item ? unit(item.used)+' / '+unit(item.total) : '';
function draw(source) {
  if (!panel) return;
  const m = source.metrics;
  const data = panel.content;
  data.replaceChildren();
  if (!m) {
    panel.message(t(source.metricsError || 'busy'),source.metricsError ? 'error' : 'hint');
    return;
  }
  panel.message();
  const trend = el('div','trend');
  for (const cpu of source.trend) {
    const bar = el('i',tone(cpu));
    bar.title = percent(cpu);
    bar.style.height = Math.max(cpu || 0,2)+'%';
    trend.append(bar);
  }
  const block = el('div','resourceBody',el('div','row',el('h3','grow',t('loadStats')),
    el('small','hint',m.at.toLocaleTimeString(state.language))),
    el('div','gauges',gauge('CPU',m.cpu,m.uptime || ''),gauge('RAM',m.memory?.usage,capacity(m.memory))),
    trend,extraMetrics(m),el('h3','',t('volumes')),el('div','gauges',...m.disks.map(d => gauge(d.name,d.usage,capacity(d)))),
    el('h3','',t('sessions')+' · '+m.users.length));
  if (m.users.length) block.append(el('pre','',m.users.join('\n')));
  else block.append(el('p','hint',t('noUsers')));
  if (m.sessions.length) block.append(el('h3','','systemd · loginctl'),el('pre','',m.sessions.join('\n')));
  data.append(block);
}

export function monitor(tab) {
  shown = tab || local;
  const source = shown;
  const ui = panel = sheet(tab,'resources','Activity');
  const interval = choice('refreshRate',[0,5,10,30,60].map(n => [n,n ? n+' s' : t('manualRefresh')]),options.seconds);
  const threshold = choice('threshold',[[70,'70% / 90%'],[80,'80% / 95%'],[85,'85% / 98%']],options.warn);
  function adjust() {
    options.seconds = Number(interval.value);
    options.warn = Number(threshold.value);
    options.critical = ({70:90,80:95,85:98})[options.warn];
    persist();
    draw(source);
    paint(source);
  }
  interval.onchange = threshold.onchange = adjust;
  ui.toolbar.append(el('label','row',t('refreshRate'),interval),el('label','row',t('threshold'),threshold),
    button('refresh',() => refresh(source),'RefreshCw','icon'));
  ui.bottom.append(el('p','hint',t(tab?.profile.wsl ? 'wslMetrics' : tab ? 'linuxMetrics' : 'localMetrics')));
  ui.signal.addEventListener('abort',() => { panel = shown = null; });
  draw(source);
  refresh(source);
}

function persist() {
  try { localStorage.setItem('monitorOptions',JSON.stringify(options)); } catch { }
}

export function toggleHighlight() {
  options.highlight = !options.highlight;
  persist();
  window.dispatchEvent(new Event('highlightChanged'));
}
export const highlightOn = () => options.highlight;

const summary = el('span','cut grow');
// Controls of the active remote desktop (RDP), kept in the status line instead of a strip above it.
export const footerTools = el('div','footerTools');
const meters = buttonPlaceholder();
function buttonPlaceholder() {
  const node = el('button','meters');
  node.type = 'button';
  node.onclick = () => monitor(current === local ? null : current);
  return node;
}
function paint(source) {
  const m = source.metrics;
  const title = target(source === local ? null : source);
  meters.title = t('resources')+' · '+title;
  if (!m) {
    meters.replaceChildren(icon('Activity'),t(source.metricsError ? 'metricsUnavailable' : options.seconds ? 'busy' : 'resources'));
    return;
  }
  const d = m.disks[0];
  const item = (name,label,value,detail) => {
    const n = el('span','metric '+tone(value),icon(name),el('span','metricLabel',label),percent(value));
    n.title = [title,label,detail].filter(Boolean).join(' · ');
    return n;
  };
  meters.replaceChildren(item('Cpu','CPU',m.cpu),item('MemoryStick','RAM',m.memory?.usage,capacity(m.memory)),
    item('HardDrive',d?.name ?? t('volumes'),d?.usage,capacity(d)),
    el('span','metric',icon('Users'),String(m.users.length)));
}
export function footer(tab,text,disabled) {
  const bar = document.querySelector('footer');
  const source = !tab || tab.profile.powerShell && !tab.profile.powerShell.remote ? local :
    tab.status === 'connected' && !tab.profile.powerShell && !tab.profile.rdp && !tab.profile.vnc ? tab : null;
  if (!bar.contains(summary)) bar.replaceChildren(icon('Activity'),summary,meters,footerTools);
  summary.textContent = text;
  summary.title = text;
  if (current !== source) { current = source; if (source) paint(source); }
  meters.hidden = !source || disabled;
  if (meters.hidden) return;
  if (source !== local && source.lastPoll < source.started) {
    source.metrics = source.lastPoll = null;
    source.trend = [];
  }
  if (!source.metrics) paint(source);
  if (options.seconds && !document.hidden && Date.now()-(source.lastPoll || 0) >=
      1000*(source.metricsError ? Math.max(30,options.seconds) : options.seconds)) refresh(source);
}

export function dashboard(getSessions) {
  const ui = sheet(null,'dashboard','ChartNoAxesCombined');
  const interval = choice('refreshRate',[[0,t('manualRefresh')],[10,'10 s'],[30,'30 s'],[60,'60 s']],30);
  const span = choice('history',[[300,'5 min'],[3600,'1 h'],[86400,'24 h']],3600);
  const graph = choice('loadStats',[['cpu','CPU'],['ram','RAM'],['disk',t('volumes')]],'cpu');
  const sources = [local,...getSessions().filter(s => s.status === 'connected' && s.term && !s.profile.powerShell)];
  const cards = new Map();
  const selected = new Set();
  const grid = el('div','fleet');
  const actions = choice('diagnostics',[
    ['linuxStats',t('loadStats')],['linuxProcesses',t('processes')],['linuxServices','systemd'],
    ['linuxTimers','Cron · timers'],['linuxNet','TCP · UDP'],['nginxCheck','nginx -t'],['linuxCheck',t('linuxAudit')]
  ]);
  const run = button('checkSelected',diagnose,'Play');
  run.disabled = true;
  const alert = el('span','warning');
  const reload = button('refresh',poll,'RefreshCw','icon');
  ui.toolbar.append(el('label','row',t('refreshRate'),interval),span,graph,el('span','grow'),alert,reload);
  const matrix = el('table','fleetTable');
  const services = el('div','serviceList');
  const checks = preference('endpoints',[]);
  const alerts = input('notifications','','checkbox');
  alerts.checked = !!options.alerts;
  alerts.onchange = () => { options.alerts = alerts.checked; persist(); };
  ui.toolbar.append(el('label','row',alerts,t('notifications')),button('addProbe',addProbe,'Plus'));
  ui.content.append(el('div','matrix',matrix),services,grid);
  ui.bottom.append(el('span','grow hint',t('readOnlyGroup')),actions,run);
  let timer;
  for (const source of sources) {
    const name = target(source === local ? null : source);
    const pick = el('input');
    pick.type = 'checkbox';
    pick.hidden = source === local;
    pick.setAttribute('aria-label',name);
    pick.onchange = () => {
      if (pick.checked) selected.add(source);
      else selected.delete(source);
      run.disabled = selected.size === 0;
    };
    const detail = el('div','fleetData');
    grid.append(el('div','fleetCard',el('div','row',pick,
      el('strong','grow cut',name),button('resources',() => monitor(source === local ? null : source),'Activity','icon')),detail));
    cards.set(source,detail);
  }
  function show() {
    let count = 0;
    const rows = [el('tr','',...[t('host'),'CPU','RAM',t('volumes'),'Ping',t('status')].map(name => el('th','',name)))];
    const inventory = [...sources];
    const connected = new Set(sources.map(s => s.profile?.id));
    for (const profile of state.profiles) if (!connected.has(profile.id)) inventory.push({profile});
    for (const s of inventory) {
      const m = s === local || s.status === 'connected' ? s.metrics : null;
      const values = [m?.cpu,m?.memory?.usage,m?.disks[0]?.usage];
      const probe = checks.find(p => p.host === s.profile?.host && p.method === 'ping');
      const port = checks.find(p => p.host === s.profile?.host && p.method === 'tcp' && p.port === s.profile?.port);
      const online = s === local && !!m || s.status === 'connected' || port?.ok || probe?.ok;
      const status = values.some(v => v >= options.critical) ? 'hostCritical' : online ? 'hostOnline' :
        port?.ok === false || probe?.ok === false ? 'hostOffline' : 'unknownHost';
      rows.push(el('tr','',el('td','',s === local ? t('thisPC') : s.profile.name),
        ...values.map(v => el('td',tone(v),percent(v))),el('td','',probe?.output || '—'),
        el('td',status === 'hostOnline' ? 'accent' : status === 'unknownHost' ? 'hint' : 'error',t(status))));
    }
    matrix.replaceChildren(...rows);
    for (const [s,card] of cards) {
      card.replaceChildren();
      if (s !== local && s.status !== 'connected') { card.append(t('disconnected')); continue; }
      const m = s.metrics;
      if (!m) { card.append(t(s.metricsError || 'busy')); continue; }
      const d = m.disks[0];
      if ([m.cpu,m.memory?.usage,d?.usage].some(v => v >= options.warn)) count++;
      const trend = el('div','trend');
      const samples = (s.samples || []).filter(item => Date.now()-item.at <= Number(span.value)*1000);
      const step = Math.ceil(samples.length/100);
      for (let i = 0; i < samples.length; i += step) {
        const bucket = samples.slice(i,i+step);
        const peak = Math.max(...bucket.map(o => o[graph.value] ?? -1));
        const bar = el('i',peak < 0 ? 'hint' : tone(peak));
        bar.title = new Date(bucket[0].at).toLocaleTimeString(state.language)+' · '+graph.selectedOptions[0].text+' '+percent(peak < 0 ? null : peak);
        bar.style.height = Math.max(2,peak)+'%';
        trend.append(bar);
      }
      card.append(extraMetrics(m));
      const gauges = [
        ['cpu',gauge('CPU',m.cpu,m.uptime || '')],
        ['ram',gauge('RAM',m.memory?.usage,capacity(m.memory))],
        ['disk',gauge(d?.name || t('volumes'),d?.usage,capacity(d))]
      ];
      for (const [metric,node] of gauges) {
        card.append(node);
        if (graph.value === metric) card.append(trend);
      }
      card.append(el('small','hint',t('sessions')+' '+m.users.length+' · '+m.at.toLocaleTimeString(state.language)));
    }
    alert.textContent = count ? '≥ '+options.warn+'% · '+count : '';
  }
  async function poll() {
    clearTimeout(timer);
    if (reload.disabled || ui.signal.aborted) return;
    reload.disabled = true;
    const queue = [...sources];
    const checksQueue = [...checks];
    async function check() {
      while (checksQueue.length && !ui.signal.aborted) {
        const item = checksQueue.shift();
        const id = crypto.randomUUID();
        const stop = () => call('stopProbe',{id}).catch(() => {});
        ui.signal.addEventListener('abort',stop,{once:true});
        try {
          const r = await call('probe',{id,host:item.host,method:item.method,port:item.port});
          item.ok = ['success','open'].includes(r.status);
          item.output = item.method === 'tls' ? t(r.status)+' '+(r.text.match(/-?\d+ d\)/)?.[0].slice(0,-1) || '') : r.text || t(r.status);
        } catch(e) { item.ok = false; item.output = t(e); }
        finally { ui.signal.removeEventListener('abort',stop); }
        if (options.alerts && !item.ok && !item.warned && !ui.signal.aborted)
          call('alert',{text:item.host+' · '+item.method+' · '+item.output}).catch(() => {});
        item.warned = !item.ok;
        showChecks();
      }
    }
    async function worker() {
      while (queue.length && !ui.signal.aborted) {
        const s = queue.shift();
        if (s === local || s.status === 'connected') await refresh(s,ui.signal);
        show();
      }
    }
    await Promise.all([worker(),worker(),worker(),check(),check()]);
    show();
    reload.disabled = false;
    if (+interval.value && !ui.signal.aborted) timer = setTimeout(poll,1000*Number(interval.value));
  }
  async function addProbe() {
    const method = choice('addProbe',['ping','tcp','tls',['web','HTTP(S)']]);
    const host = input('host',sources.find(s => s.profile && !s.profile.wsl)?.profile.host || '');
    const port = input('port',443,'number');
    port.min = 1; port.max = 65535;
    method.onchange = () => { port.hidden = ['ping','web'].includes(method.value); };
    method.onchange();
    if (!await modal('addProbe',[method,host,port,el('p','hint',t('probeHint'))],[['cancel',''],['save','yes','primary']],host)) return;
    if (checks.length >= 100 || !host.value.trim() || /[?#@\s]/.test(host.value.trim()) || !port.reportValidity()) return ui.message(t('invalid'));
    checks.push({method:method.value,host:host.value.trim(),port:+port.value || 443});
    await saveChecks();
    poll();
  }
  async function saveChecks() {
    await remember('endpoints',checks.map(({host,method,port}) => ({host,method,port})));
    showChecks();
  }
  function showChecks() {
    services.replaceChildren();
    for (const item of checks) services.append(el('div','serviceRow',el('strong','grow',item.method.toUpperCase()+' · '+item.host+
      (['tcp','tls'].includes(item.method) ? ':'+item.port : '')),el('span',item.ok ? 'accent' : 'warning',item.output || '…'),
      button('remove',async () => {
        if (!await confirmAction('remove',item.host,'remove')) return;
        checks.splice(checks.indexOf(item),1);
        await saveChecks(); show();
      },'Trash2','icon')));
  }
  showChecks();
  async function diagnose() {
    const view = sheet(null,actions.selectedOptions[0].text,'ListChecks');
    const action = actions.value;
    const queue = [...selected];
    const list = el('div','resourceBody');
    view.content.append(list);
    async function worker() {
      while (queue.length && !view.signal.aborted) {
        const tab = queue.shift();
        const out = el('pre','',t('busy'));
        list.append(el('h3','',target(tab)),out);
        try { out.textContent = (await remote(tab,{action},view.signal)).text || t('nothing'); }
        catch(e) { out.textContent = t(e); out.classList.add('error'); }
      }
    }
    await Promise.all([worker(),worker(),worker()]);
  }
  ui.signal.addEventListener('abort',() => clearTimeout(timer));
  interval.onchange = poll;
  graph.onchange = span.onchange = show;
  show();
  poll();
}

function extraMetrics(m) {
  return el('small','hint',[
    m.load && t('metricLoad')+' '+m.load,m.swap && t('metricSwap')+' '+capacity(m.swap),m.temp && m.temp+' °C',
    m.networkRate && 'RX/TX '+m.networkRate,m.ioRate && t('metricDisk')+' '+m.ioRate
  ].filter(Boolean).join(' · '));
}
