import { el,t,call,button,icon,state } from './ui.js';
import { remote,sheet,choice,target } from './workbench.js';

const local = {};
const options = { warn:80,critical:95,seconds:10,highlight:true };
try { Object.assign(options,JSON.parse(localStorage.getItem('monitorOptions') || '{}')); } catch { }
let panel,shown;
const unit = kb => kb >= 1048576 ? (kb/1048576).toFixed(1)+' GiB' : Math.round(kb/1024)+' MiB';
const tone = value => value == null ? 'hint' : value >= options.critical ? 'error' : value >= options.warn ? 'warning' : 'accent';
const percent = p => p == null ? '—' : p+'%';
const ratio = (a,b) => b > 0 ? Math.min(100,Math.max(0,Math.round(100*a/b))) : null;

export function parseMetrics(text) {
  const cpus = [],disks = [],users = [],sessions = [];
  let memory,uptime;
  for (const line of text.split(/\r?\n/)) {
    const [kind,a,b,p,...name] = line.split(/\s+/);
    if (kind === 'cpu' && Number.isFinite(+a) && Number.isFinite(+b)) cpus.push([+a,+b]);
    if (kind === 'mem' && +a > 0 && +b >= 0) memory = { usage:ratio(a-b,+a),used:a-b,total:+a };
    if (kind === 'disk' && +a > 0 && +b >= 0)
      disks.push({ usage:parseInt(p),used:+b,total:+a,name:name.join(' ') });
    if (kind === 'user') users.push(line.slice(5));
    if (kind === 'session') sessions.push(line.slice(8));
    if (kind === 'up') uptime = line;
  }
  if (!users.length && sessions.length) users.push(...sessions.splice(0));
  if (cpus.length < 2 && !memory && !disks.length) throw 'metricsUnavailable';
  const total = cpus.length >= 2 ? cpus[1][0]-cpus[0][0] : 0;
  const cpu = total > 0 ? ratio(total-(cpus[1][1]-cpus[0][1]),total) : null;
  disks.sort((a,b) => b.usage-a.usage);
  return { cpu,memory,disks,users,sessions,uptime,at:new Date() };
}

async function refresh(source) {
  if (source.busyMetrics) return;
  source.busyMetrics = true;
  const generation = source.started;
  try {
    const text = source === local ? await call('localResources') : (await remote(source,{ action:'metrics' })).text;
    if (generation !== source.started) return;
    const sample = parseMetrics(text);
    source.metrics = sample;
    source.metricsError = '';
    source.trend = [...(source.trend || []),sample.cpu].slice(-60);
  } catch (err) {
    source.metricsError = typeof err === 'string' ? err : 'metricsUnavailable';
    source.metrics = null;
  } finally {
    source.lastPoll = Date.now();
    source.busyMetrics = false;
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
    trend,el('h3','',t('volumes')),el('div','gauges',...m.disks.map(d => gauge(d.name,d.usage,capacity(d)))),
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
    tab.status === 'connected' && !tab.profile.powerShell && !tab.profile.rdp ? tab : null;
  if (!bar.contains(summary)) bar.replaceChildren(icon('Activity'),summary,meters);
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
