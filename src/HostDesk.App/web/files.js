import { $, el, button, input, icon, t, date, state, call, notify } from './ui.js';

const panel = $('#files');
let shown;

export function hideFiles() {
  shown = null;
  panel.hidden = $('#right').hidden = true;
}

export function toggleFiles(tab) {
  if (!tab?.files || tab.status !== 'connected') return notify('noFiles');
  tab.filesOpen = shown !== tab;
  if (tab.filesOpen) showFiles(tab);
  else hideFiles();
}

async function operate(tab, op, args = {}) {
  if (tab.busy) return;
  tab.busy = true;
  tab.error = null;
  tab.message = 'busy';
  tab.retry = () => operate(tab,op,args);
  const start = performance.now();
  tab.progress = ({ done, total }) => {
    const speed = Math.round(done / 1024 * 1000 / Math.max(1,performance.now()-start));
    tab.progressText = Math.floor(total ? 100*done/total : 100) + '% · ' + speed + ' ' + t('speed');
    if (shown === tab) {
      $('#meter').value = total ? done/total : 1;
      $('#amount').textContent = tab.progressText;
    }
  };
  if (shown === tab) render(tab);
  let refresh = false;
  try {
    const result = await call(op,{ id:tab.id,...args });
    if (op === 'list') {
      tab.entries = result.entries;
      tab.path = result.path;
      tab.message = null;
    } else {
      tab.message = 'done';
      refresh = op === 'upload';
    }
  } catch (error) {
    tab.message = null;
    tab.error = error;
    if (op === 'list') tab.entries = null;
  } finally {
    tab.busy = false;
    tab.progress = null;
    tab.progressText = '';
    if (shown === tab) render(tab);
  }
  if (refresh) await operate(tab,'list',{ path:tab.path });
}

export function showFiles(tab) {
  shown = tab;
  panel.hidden = $('#right').hidden = false;
  if (innerWidth <= 768) $('#side').hidden = true;
  if (!tab.entries && !tab.busy) operate(tab,'list',{ path:tab.path });
  else render(tab);
}

function render(tab) {
  const list = path => operate(tab,'list',{ path });
  const path = input('path',tab.path);
  path.className = 'mono grow';
  path.onkeydown = event => { if (event.key === 'Enter') list(path.value); };
  const filter = input('filename',tab.filter);
  filter.className = 'grow';
  const hidden = input('hidden','','checkbox');
  hidden.checked = !!tab.hidden;
  const upload = button('upload', () => operate(tab,'upload'),'Upload');
  upload.disabled = !tab.entries;
  const table = el('table');
  const scroll = el('div','scroll',table);
  panel.replaceChildren(
    el('div','row',el('h3','grow',t('files')),button('close', () => toggleFiles(tab),'X','icon')),
    el('div','row',button('up', () => list('..'),'ArrowUp','icon'),path,
      button('refresh', () => list(path.value),'RefreshCw','icon')),
    el('div','row',filter,el('label','row',hidden,t('hidden'))),
    el('div','row',upload),scroll);
  if (tab.busy) {
    for (const control of panel.querySelectorAll('button,input')) control.disabled = true;
    const progress = el('progress');
    progress.id = 'meter';
    const amount = el('span','grow',tab.progressText || t('busy'));
    amount.id = 'amount';
    panel.append(progress,el('div','row',amount,button('cancel',() => call('cancel',{ id:tab.id }),'X')));
    return;
  }
  if (tab.error) panel.append(el('div','row',el('span','grow error',t(tab.error)),button('retry',tab.retry,'RotateCw')));
  if (tab.message) panel.append(el('p','accent',t(tab.message)));
  if (!tab.entries) return;

  function draw() {
    const columns = ['name','size'];
    if (panel.clientWidth > 440) columns.push('modified');
    if (panel.clientWidth > 600) columns.push('mode','owner');
    const head = el('tr');
    const sort = tab.sort || 'name';
    for (const key of columns) {
      const header = el('th','',button(key,() => {
        tab.descending = sort === key && !tab.descending;
        tab.sort = key;
        draw();
      },sort === key ? tab.descending ? 'ChevronDown' : 'ChevronUp' : null));
      if (key === 'size') header.style.width = '104px';
      if (key === 'modified') header.style.width = '150px';
      if (['mode','owner'].includes(key)) header.style.width = '60px';
      head.append(header);
    }
    table.replaceChildren(head);
    const rows = tab.entries.filter(file => (tab.hidden || !file.name.startsWith('.')) &&
      file.name.toLowerCase().includes(filter.value.toLowerCase()));
    rows.sort((a,b) => {
      const order = typeof a[sort] === 'number' ? a[sort] - b[sort] : a[sort].localeCompare(b[sort],state.language);
      return Number(b.directory)-Number(a.directory) || (tab.descending ? -order : order);
    });
    if (!rows.length) table.append(el('tr','',el('td','hint',t('emptyFolder'))));
    for (const file of rows) {
      const action = button(file.directory ? 'path' : 'download',
        () => file.directory ? list(file.name) : operate(tab,'download',{ name:file.name }),
        file.link ? 'Link' : file.directory ? 'Folder' : 'Download');
      action.disabled = file.link || !(file.directory || file.regular);
      action.title = (file.link ? t('link') : action.title) + ' · ' + file.name;
      action.setAttribute('aria-label',action.title);
      action.replaceChildren(action.firstChild,el('span','cut',file.name));
      const row = el('tr','',el('td','',action));
      for (const key of columns.slice(1)) {
        const text = key === 'modified' ? date(file.modified) : Number.isInteger(file[key])
          ? file[key].toLocaleString(state.language) : file[key];
        row.append(el('td','',text));
      }
      table.append(row);
    }
  }
  filter.oninput = () => { tab.filter = filter.value; draw(); };
  hidden.onchange = () => { tab.hidden = hidden.checked; draw(); };
  draw();
}
