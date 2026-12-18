import { el,input,button,call,t,state,filterMenu } from './ui.js';
import { sheet,choice,remote } from './workbench.js';

function severity(text) {
  if (/\b(error|critical|fatal|panic|failed|exception|err|alert|emerg)\b/i.test(text)) return 'error';
  if (/\b(warn|warning|degraded)\b/i.test(text)) return 'warning';
  if (/\b(debug|trace)\b/i.test(text)) return 'debug';
  return 'info';
}

// Fetch a bounded fresh tail on every poll. A rotation or truncation cannot append stale data.
export function logs(tab,title,source) {
  const ui = sheet(tab,'liveLogs','ScrollText',title);
  const search = input('searchLog');
  search.className = 'grow';
  const level = choice('severity',['allLevels','errorLevel','warningLevel','infoLevel','debugLevel']);
  const length = choice('linesToLoad',['100','300','1000','5000'],'300');
  const filters = filterMenu([level,length]);
  const unit = input('journalUnit');
  const wrap = input('wrap','','checkbox');
  wrap.checked = true;
  let entries = [],timer,loading = false,truncated = false,follow = false;
  const list = el('div','logLines mono');
  list.tabIndex = 0;
  const status = el('span','grow hint');
  const live = button('follow',() => {
    follow = !follow;
    live.classList.toggle('chosen',follow);
    live.setAttribute('aria-pressed',follow);
    clearTimeout(timer);
    if (follow) load();
  },'Radio');
  live.setAttribute('aria-pressed','false');
  const more = button('refresh',load,'RefreshCw','icon');
  const jump = button('lastLine',() => list.scrollTop = list.scrollHeight,'ArrowDownToLine','icon');
  ui.toolbar.append(search,filters.node,more,live);
  if (source.action === 'journal') ui.toolbar.prepend(unit);
  ui.content.append(list);
  ui.bottom.append(status,el('label','row',wrap,t('wrap')),jump);
  wrap.onchange = () => list.classList.toggle('nowrap',!wrap.checked);
  function draw(scroll = true) {
    const q = search.value.toLowerCase();
    const rows = entries.filter(row => (!level.selectedIndex || level.value === row.kind+'Level') && row.text.toLowerCase().includes(q));
    const fragment = document.createDocumentFragment();
    for (const row of rows) {
      const line = el('div','logLine '+row.kind);
      const pos = q && row.text.toLowerCase().indexOf(q);
      if (q && pos >= 0) line.append(row.text.slice(0,pos),el('mark','',row.text.slice(pos,pos+q.length)),row.text.slice(pos+q.length));
      else line.textContent = row.text;
      fragment.append(line);
    }
    if (!rows.length) fragment.append(el('p','hint',t(entries.length ? 'nothing' : 'emptyLog')));
    list.replaceChildren(fragment);
    if (scroll) list.scrollTop = list.scrollHeight;
    status.textContent = rows.length+' / '+entries.length+' · '+new Date().toLocaleTimeString(state.language)+(truncated ? ' · '+t('tailOnly') : '');
  }
  async function load() {
    if (ui.signal.aborted || loading) return;
    clearTimeout(timer);
    loading = more.disabled = true;
    ui.message(t('busy'),'hint');
    try {
      const result = source.read ? await source.read(ui.signal) :
        await remote(tab,{ ...source,lines:Number(length.value),...(source.action === 'journal' ? { name:unit.value.trim() } : {}) },ui.signal);
      const scroll = !entries.length || list.scrollHeight-list.scrollTop-list.clientHeight < 30;
      const lines = result.text.replace(/\x1b\[[0-9;]*m/g,'').trimEnd().split(/\r?\n/);
      truncated = result.truncated || lines.length > Number(length.value);
      entries = lines.slice(-Number(length.value)).filter(Boolean).map(text => ({ text,kind:severity(text) }));
      draw(scroll);
      ui.message();
    } catch (error) {
      follow = false;
      live.classList.remove('chosen');
      live.setAttribute('aria-pressed','false');
      ui.message(t(error),'error',button('retry',load,'RefreshCw'));
    } finally {
      loading = more.disabled = false;
      if (follow && !ui.signal.aborted) timer = setTimeout(load,4000);
    }
  }
  search.oninput = level.onchange = () => draw(false);
  length.onchange = load;
  unit.onkeydown = event => { if (event.key === 'Enter') load(); };
  ui.signal.addEventListener('abort',() => clearTimeout(timer));
  load();
  search.focus();
}
