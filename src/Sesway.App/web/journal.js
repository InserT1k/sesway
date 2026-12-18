import { el, button, input, t, state, call, modal, icon } from './ui.js';

// The journal file keeps only the operation, its result and a profile id (docs/SECURITY.md).
// Everything a person reads here is built at display time from the current workspace.

const groups = {
  sessions:['connect','disconnect','gateway','rdp','rdpCertificate','forget','forgetRdp','elevate','sudoRevoke','forgetSudo'],
  profiles:['save','remove','folder','import','export'],
  secrets:['saveSecret','forgetSecret','copySecret','master','hello','lock','installKey','renameKey','addAgent',
    'changePhrase','importKey','generateKey','removeKey'],
  files:['transfer','relay','writeDocument','manage'],
  app:['settings','backupSettings','restoreSettings','offlineUpdate','bundle'],
  checks:['dns','tcp','tls','ping','trace','shaText','shaFile','compare','compareFiles']
};
const groupOf = operation => Object.keys(groups).find(name => groups[name].includes(operation)) || 'app';
const day = 86400000;
const localDay = value => { const d = new Date(value); d.setHours(0,0,0,0); return d.getTime(); };

function outcome({ operation,status }) {
  if (status === 'success') return 'ok';
  if (operation === 'rdpCertificate') return status === 'changed' ? 'warn' : 'ok';
  // Closing a session tab cancels its connection: that is a normal end, not a failure.
  if (status === 'cancelled') return operation === 'connect' ? 'ok' : 'cancel';
  return 'fail';
}

function title(event) {
  const { operation,status } = event;
  if (operation === 'rdpCertificate') return t('event.rdpCertificate.' + (status === 'changed' ? 'changed' : 'trusted'));
  if (operation === 'connect' && status === 'cancelled') return t('event.connect.closed');
  const result = outcome(event) === 'ok' ? 'ok' : 'fail';
  if (groups.checks.includes(operation)) return t('event.check.' + result).replace('{name}',t(operation));
  const key = 'event.' + operation + '.' + result;
  const text = t(key);
  return text === key ? t(operation) : text;
}

// Error codes are translation keys; a code that is not one (a raw server reply) stays as is.
function detail(event) {
  const kind = outcome(event);
  if (kind === 'warn') return t('event.rdpCertificate.hint');
  return kind === 'fail' ? t(event.status) : '';
}

function address(profile) {
  if (profile.wsl) return 'WSL · ' + (profile.wsl.distribution || t('wslDefault'));
  if (profile.powerShell && !profile.powerShell.remote) return t('thisPC');
  if (profile.rdp) return profile.host;
  return (profile.user ? profile.user + '@' : '') + profile.host;
}

export function describeEvents(lines, profiles) {
  const parse = line => { try { return JSON.parse(line); } catch { return null; } };
  const known = new Map(profiles.map(p => [p.id,p]));
  return lines.map(parse).filter(e => e?.operation && e?.utc && !Number.isNaN(Date.parse(e.utc))).map(event => {
    const profile = event.profile ? known.get(event.profile) : null;
    return {
      ...event,
      group:groupOf(event.operation),
      result:outcome(event),
      title:title(event),
      detail:detail(event),
      profileName:profile?.name ?? (event.profile ? t('logGoneProfile') : ''),
      address:profile ? address(profile) : '',
      gone:Boolean(event.profile && !profile)
    };
  });
}

function heading(time) {
  const today = localDay(Date.now());
  const options = { day:'numeric',month:'long',year:'numeric' };
  const text = new Date(time).toLocaleDateString(state.language,options);
  if (time === today) return t('logToday') + ' · ' + text;
  if (time === today - day) return t('logYesterday') + ' · ' + text;
  return text.charAt(0).toUpperCase() + text.slice(1);
}

const symbols = { ok:'CircleCheck',fail:'CircleX',cancel:'CircleMinus',warn:'TriangleAlert' };
const resultNames = { ok:'logResultOk',fail:'logResultFail',cancel:'cancelled',warn:'logResultWarn' };

function row(event) {
  const time = el('time','logTime',new Date(event.utc).toLocaleTimeString(state.language));
  time.dateTime = event.utc;
  time.title = new Date(event.utc).toLocaleString(state.language) + ' · UTC ' + event.utc.slice(0,19).replace('T',' ');
  const mark = el('span','logMark ' + event.result,icon(symbols[event.result]));
  mark.setAttribute('role','img');
  mark.setAttribute('aria-label',t(resultNames[event.result]));
  const body = el('div','logBody',el('div','logTitle',event.title));
  if (event.profileName) {
    const who = el('div','logWho',icon('Server'),el('span',event.gone ? 'gone' : 'name',event.profileName));
    if (event.address) who.append(el('span','logAddress',event.address));
    body.append(who);
  }
  if (event.detail) body.append(el('div','logDetail ' + event.result,event.detail));
  const item = el('li','logRow ' + event.result,time,mark,body,el('span','logBadge ' + event.result,t(resultNames[event.result])));
  return item;
}

function choice(label,entries) {
  const field = el('select');
  field.setAttribute('aria-label',t(label));
  field.title = t(label);
  for (const [value,name] of entries) field.add(new Option(name,value));
  return field;
}

function save(format,events) {
  if (format === 'json') {
    const data = events.map(({ utc,operation,status,profile,title,detail,profileName,result }) =>
      ({ utc,local:new Date(utc).toLocaleString(state.language),action:title,result,details:detail || undefined,
        profileName:profileName || undefined,operation,status,profile:profile || undefined }));
    return call('saveText',{ format:'json',text:JSON.stringify(data,null,2) });
  }
  const columns = ['logColTime','logColAction','logColResult','logColProfile','logColDetails','logColOperation','logColProfileId'];
  const quote = value => '"' + String(value ?? '').replaceAll('"','""') + '"';
  const text = [columns.map(key => quote(t(key))).join(','),...events.map(e => [new Date(e.utc).toLocaleString(state.language),
    e.title,t(resultNames[e.result]),e.profileName,e.detail,e.operation + ' · ' + e.status,e.profile].map(quote).join(','))].join('\r\n');
  return call('saveText',{ format:'csv',text:'\ufeff' + text });
}

export async function logViewer() {
  const events = describeEvents(await call('events'),state.profiles);
  const search = input('logFilter','','search');
  const searchBox = el('label','logSearch',icon('Search'),search);
  const present = new Set(events.map(e => e.group));
  const group = choice('logType',[['',t('logAllActions')],
    ...Object.keys(groups).filter(name => present.has(name)).map(name => [name,t('logGroup.' + name)])]);
  const result = choice('logResult',[['',t('logAllResults')],['ok',t('logOnlyOk')],['fail',t('logOnlyFail')]]);
  const profiles = [...new Map(events.filter(e => e.profile).map(e => [e.profile,e.profileName])).entries()]
    .sort((a,b) => a[1].localeCompare(b[1],state.language));
  const profile = choice('logProfile',[['',t('logAllProfiles')],...profiles]);
  profile.hidden = !profiles.length;
  const period = choice('logPeriod',[['',t('logAllTime')],['0',t('logToday')],['7',t('logWeek')],['30',t('logMonth')]]);
  const summary = el('span','logSummary');
  const reset = button('logReset',() => {
    search.value = group.value = result.value = profile.value = period.value = '';
    draw();
    search.focus();
  },'FilterX','link');
  let visible = [];
  const json = button('logJson',() => save('json',visible),'Download');
  const csv = button('logCsv',() => save('csv',visible),'Download');
  const list = el('div','logList');
  list.tabIndex = 0;
  list.setAttribute('aria-label',t('log'));
  list.setAttribute('aria-live','polite');

  function draw() {
    const query = search.value.trim().toLowerCase();
    const since = period.value === '' ? 0 : localDay(Date.now()) - Number(period.value) * day;
    visible = events.filter(e => (!group.value || e.group === group.value)
      && (!result.value || (result.value === 'ok' ? e.result === 'ok' : e.result === 'fail' || e.result === 'warn'))
      && (!profile.value || e.profile === profile.value)
      && (!since || Date.parse(e.utc) >= since)
      && (!query || [e.title,e.detail,e.profileName,e.address,new Date(e.utc).toLocaleString(state.language)]
        .join(' ').toLowerCase().includes(query)));
    const filtered = Boolean(query || group.value || result.value || profile.value || period.value);
    const failures = visible.filter(e => e.result === 'fail').length;
    summary.replaceChildren(el('span','',(filtered ? t('logShown').replace('{n}',visible.length).replace('{total}',events.length)
      : t('logTotal').replace('{n}',events.length))));
    if (failures) summary.append(el('span','logFailures',t('logFailures').replace('{n}',failures)));
    reset.hidden = !filtered;
    json.disabled = csv.disabled = !visible.length;
    if (!visible.length) {
      list.replaceChildren(el('div','logEmpty',icon(filtered ? 'SearchX' : 'ScrollText'),
        el('strong','',t(filtered ? 'logNothingFound' : 'emptyLog')),el('span','hint',t(filtered ? 'logNothingHint' : 'logEmptyHint'))));
      return;
    }
    const sections = [];
    let current;
    for (const event of visible.slice(0,500)) {
      const key = localDay(event.utc);
      if (current?.key !== key) {
        current = { key,items:el('ol','logItems') };
        sections.push(el('section','logDay',el('h3','',heading(key)),current.items));
      }
      current.items.append(row(event));
    }
    if (visible.length > 500) sections.push(el('p','hint logMore',t('logMore')));
    list.replaceChildren(...sections);
  }
  for (const field of [group,result,profile,period]) field.onchange = draw;
  search.oninput = draw;
  draw();
  const head = el('div','logHead',el('p','hint',t('logIntro')));
  const filters = el('div','logFilters',searchBox,group,result,profile,period);
  const bar = el('div','logBar',summary,reset,el('span','grow'),el('span','hint',t('logSaveAs')),json,csv);
  await modal('log',[head,filters,bar,list],[['close','']],search);
}
