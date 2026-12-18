import { el, button, input, t, state, date, call, modal, notify } from './ui.js';

let last = '';
window.addEventListener('session', ({detail}) => {
  if (detail.kind === 'logError') notify('denied');
});

function textArea(key) {
  const control = el('textarea','mono');
  control.placeholder = t(key);
  control.setAttribute('aria-label',t(key));
  control.maxLength = 64000;
  return control;
}

function outputActions(text) {
  return el('div','row',button('copyText',() => call('copy',{ text:text() }),'Copy'),
    button('save',() => call('saveText',{ text:text() }),'Save'));
}

export async function logViewer() {
  const filter = input('logFilter');
  const list = el('pre');
  const parse = line => { try { return JSON.parse(line); } catch { return null; } };
  const events = (await call('events')).map(parse).filter(e => e?.operation && e?.utc);
  const kind = el('select');
  kind.setAttribute('aria-label',t('logType'));
  kind.add(new Option(t('logType'),''));
  for (const operation of [...new Set(events.map(e => e.operation))].sort())
    kind.add(new Option(t(operation),operation));
  const profile = input('logProfile');
  const from = input('logFrom','','date');
  const until = input('logUntil','','date');
  let visible = [];
  const json = button('logJson',() => call('saveText',{ format:'json',text:JSON.stringify(visible,null,2) }),'Save');
  const csv = button('logCsv',() => {
    const fields = ['utc','operation','status','profile'];
    const quote = value => '"' + String(value ?? '').replaceAll('"','""') + '"';
    const text = [fields.join(','),...visible.map(event => fields.map(field => quote(event[field])).join(','))].join('\r\n');
    return call('saveText',{ format:'csv',text });
  },'Save');
  function draw() {
    const query = filter.value.toLowerCase();
    const id = profile.value.toLowerCase().trim();
    visible = events.filter(event => {
      const day = event.utc.slice(0,10);
      return (!kind.value || event.operation === kind.value) && (!id || event.profile?.toLowerCase().startsWith(id))
        && (!from.value || day >= from.value) && (!until.value || day <= until.value)
        && (JSON.stringify(event).toLowerCase().includes(query) || t(event.operation).toLowerCase().includes(query));
    });
    json.disabled = csv.disabled = !visible.length;
    list.textContent = visible.map(event => [date(event.utc),t(event.operation),t(event.status),event.profile]
      .filter(Boolean).join(' · ')).join('\n') || t('emptyLog');
  }
  for (const field of [kind,profile,filter,from,until]) field.oninput = draw;
  draw();
  await modal('log',[el('div','fields',filter,kind,profile,el('label','',t('logFrom'),from),
    el('label','',t('logUntil'),until)),list,el('div','row',json,csv)],[['close','']],filter);
}

export async function tools() {
  const method = el('select');
  method.setAttribute('aria-label',t('tools'));
  for (const key of ['dns','tcp','tls','ping','trace','shaText','shaFile','compare','compareFiles'])
    method.add(new Option(t(key),key));
  const host = input('host');
  host.className = 'grow';
  const port = input('port',443,'number');
  port.style.width = '92px';
  const target = el('div','row',host,port);
  const dnsType = el('select');
  dnsType.setAttribute('aria-label',t('dnsType'));
  dnsType.add(new Option(t('systemLookup'),''));
  for (const type of ['A','AAAA','CNAME','MX','TXT','NS','SRV','PTR']) dnsType.add(new Option(type,type));
  const resolver = input('resolver');
  resolver.hidden = true;
  dnsType.onchange = () => { resolver.hidden = !dnsType.value; };
  const dnsFields = el('div','row',dnsType,resolver);
  const sni = input('sni');
  const spaces = input('ignoreSpaces','','checkbox');
  const spacesField = el('label','row',spaces,t('ignoreSpaces'));
  const text = textArea('text');
  const expected = textArea('expected');
  const result = el('pre');
  const actions = outputActions(() => result.textContent);
  let certificate;
  const saveCert = button('pem',() => call('saveText',{ format:'pem',text:certificate }),'Save');
  actions.append(saveCert);
  const run = button('run',execute,'Play','primary');
  const cancel = button('cancel', () => call('stopOperation'),'X');
  result.hidden = actions.hidden = cancel.hidden = true;
  method.onchange = () => {
    const hash = method.value.startsWith('sha');
    const compare = method.value === 'compare';
    text.hidden = !compare && method.value !== 'shaText';
    target.hidden = hash || compare;
    port.hidden = !['tcp','tls'].includes(method.value);
    expected.hidden = !hash && !compare;
    sni.hidden = method.value !== 'tls';
    dnsFields.hidden = method.value !== 'dns';
    spacesField.hidden = !compare && method.value !== 'compareFiles';
    target.hidden ||= method.value === 'compareFiles';
    expected.value = '';
    expected.placeholder = t(compare ? 'other' : 'expected');
    actions.hidden = result.hidden = true;
  };
  method.onchange();
  async function execute() {
    run.disabled = method.disabled = true;
    actions.hidden = true;
    result.hidden = cancel.hidden = false;
    result.textContent = t('busy');
    saveCert.hidden = true;
    try {
      const response = await call('check',{ method:method.value,host:host.value.trim(),port:Number(port.value),
        text:text.hidden ? '' : text.value,expected:expected.hidden ? '' : expected.value,
        sni:sni.hidden ? '' : sni.value.trim(),ignoreSpaces:!spacesField.hidden && spaces.checked,
        dnsType:dnsFields.hidden ? '' : dnsType.value,resolver:dnsFields.hidden || resolver.hidden ? '' : resolver.value.trim() });
      result.className = response.status === 'expires' ? 'warning' :
        ['open','success','equal'].includes(response.status) ? '' : 'error';
      last = [t(response.operation),response.target,date(response.started),
        response.milliseconds+' '+t('ms'),t(response.status)].filter(Boolean).join(' · ') + '\n' + response.text;
      result.textContent = last;
      actions.hidden = false;
      certificate = response.pem;
      saveCert.hidden = !certificate;
    } catch (error) { result.textContent = t(error); }
    finally {
      cancel.hidden = true;
      run.disabled = method.disabled = false;
    }
  }
  await modal('tools',[method,target,dnsFields,sni,text,expected,spacesField,el('div','row',run,cancel),result,actions,
    button('diagnostics',diagnostics,'Archive')],[['close','']],method);
  if (run.disabled) await call('stopOperation');
}

async function diagnostics() {
  const sources = {
    system:() => call('system'),
    log:async () => (await call('events')).join('\n'),
    profiles:() => state.profiles.map(p => p.name + ' · ' + p.host).join('\n'),
    attachment:() => call('attachment')
  };
  if (last) sources.includeResult = () => last;
  const checks = Object.keys(sources).map(key => {
    const checkbox = input(key,'','checkbox');
    checkbox.checked = key === 'system';
    return [key,checkbox];
  });
  const options = checks.map(([key,field]) => el('label','row',field,t(key)));
  if (!await modal('diagnostics',options,[['cancel',''],['review','ok','primary']])) return;
  const files = {};
  for (const [key,field] of checks) {
    if (!field.checked) continue;
    const data = await sources[key]();
    if (data.length > 180000) return notify('invalid');
    files[key.toLowerCase()+'.txt'] = data;
  }
  if (!Object.keys(files).length) return notify('invalid');
  const contents = Object.entries(files).map(([name,data]) => {
    const entry = el('details','',el('summary','',name + ' · ' + new Blob([data]).size + ' B'),
      el('pre','',data),button('remove',() => { delete files[name]; entry.remove(); },'Trash2'));
    return entry;
  });
  const hide = input('hideHosts','','checkbox');
  if (!await modal('review',[...contents,el('label','row',hide,t('hideHosts'))],
    [['cancel',''],['clean','ok','primary']])) return;
  if (!Object.keys(files).length) return notify('invalid');
  const previews = [];
  for (const [name,text] of Object.entries(files)) {
    files[name] = await call('clean',{ text,hide:hide.checked });
    const entry = el('details','',el('summary','',name),el('pre','',files[name]));
    entry.open = true;
    previews.push(entry);
  }
  if (!await modal('clean',[el('p','warning',t('warningReview')),...previews],
    [['cancel',''],['saveZip','ok','primary']])) return;
  try {
    await call('bundle',{ files });
    await modal('diagnostics',[el('p','accent',t('saved')),
      button('showFolder',() => call('revealBundle'),'FolderOpen')],[['finish','']]);
  } catch (error) { await modal('diagnostics',[el('p','error',t(error))],[['close','']]); }
}
