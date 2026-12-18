import { sessions } from './sessions.js';
import { sheet,choice,target,task,approveProduction } from './workbench.js';
import { editRemote, tailFile } from './editor.js';
import { $, el, button, input, icon, t, date, state, call, notify, modal, confirmAction } from './ui.js';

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
  else { hideFiles(); tab.term?.focus(); }
}

async function operate(tab, op, args = {}) {
  if (tab.busy) return;
  tab.busy = true;
  tab.error = null;
  tab.message = 'busy';
  tab.retry = () => operate(tab,op,args);
  if (shown === tab) render(tab);
  let refresh = false;
  try {
    const result = await call(op,{ id:tab.id,...args });
    if (op === 'list') {
      tab.entries = result.entries;
      tab.path = result.path;
      tab.message = null;
    } else {
      if (args.action === 'viewFile')
        await modal('viewFile',[el('strong','mono',args.name),el('pre','',result)],[['close','']]);
      else refresh = true;
      tab.message = null;
    }
  } catch (error) {
    tab.message = null;
    tab.error = error;
    if (op === 'list') tab.entries = null;
  } finally {
    tab.busy = false;

    if (shown === tab) render(tab);
  }
  if (refresh || tab.reload) { tab.reload = false; await operate(tab,'list',{ path:tab.path }); }
}

export function refreshFiles(tab) {
  if (tab.busy) tab.reload = true;
  else if (shown === tab) operate(tab,'list',{ path:tab.path });
  else tab.entries = null;
}

async function manage(tab,action,file) {
  let name = file?.name || '';
  let value = '';
  if (action === 'removeFile') {
    if (!await confirmAction('remove',name,'remove')) return;
  } else if (action !== 'viewFile') {
    const field = input(action,action === 'permissions' ? file.mode : name);
    const error = el('p','error');
    const result = await modal(action,[field,error],[['cancel',''],['save','yes','primary']],field,() => {
      if (action === 'permissions' ? /^[0-7]{3}$/.test(field.value) :
        field.value.trim() && !['.','..'].includes(field.value) && !field.value.includes('/')) return true;
      error.textContent = t('invalid');
      return false;
    });
    if (!result) return;
    if (action === 'newFolder') name = field.value;
    else value = field.value;
  }
  try { await approveProduction(tab); } catch { return; }
  await operate(tab,'manage',{ action,name,value });
}

export async function openConfig(tab,path,name) {
  if (tab.busy) throw 'busy';
  await operate(tab,'list',{path});
  if (tab.error) throw tab.error;
  return editRemote(tab,name,() => refreshFiles(tab));
}

function relay(tab,file) {
  const ui = sheet(tab,'relay','ArrowLeftRight',file.name);
  const perform = task(ui);
  const others = sessions().filter(s => s !== tab && s.files && s.status === 'connected' && s.entries && s.path);
  const select = choice('relay',others.map(s => [s.id,target(s)+' · '+s.path]));
  const name = input('name',file.name);
  const progress = el('progress');
  progress.hidden = true;
  const info = el('div','resourceBody',el('p','hint',t('relayHint')),select,name,progress);
  ui.content.append(info);
  window.addEventListener('session',({detail}) => {
    if (detail.kind === 'relayProgress' && detail.id === tab.id)
      progress.value = detail.total ? detail.done/detail.total : 1;
  },{signal:ui.signal});
  const go = button('relay',async () => {
    const dest = others.find(s => s.id === select.value);
    const newName = name.value;
    if (!dest || !newName || /[\/\\]/.test(newName)) return ui.message(t('invalid'));
    if (!await confirmAction('relay',target(dest)+'   '+dest.path+'/'+newName,'continue')) return;
    try { await approveProduction(dest); } catch { return; }
    progress.hidden = false;
    progress.value = 0;
    await perform(async signal => {
      const cancel = () => call('cancel',{id:tab.id});
      signal.addEventListener('abort',cancel,{once:true});
      try {
        await call('relay',{id:tab.id,profileId:tab.profile.id,folder:tab.path,name:file.name,
          destination:dest.id,targetFolder:dest.path,newName});
        refreshFiles(dest);
        progress.value = 1;
        go.disabled = true;
        info.append(el('strong','accent',t('saved')));
      } finally { signal.removeEventListener('abort',cancel); }
    },true);
  },'ArrowRight','primary');
  go.disabled = !others.length;
  ui.bottom.append(go);
}

async function fileMenu(tab,file) {
  const path = tab.path.replace(/\/$/,'') + '/' + file.name;
  const actions = [['close',''],['copyPath','copy']];
  if (!file.link && (file.regular || file.directory)) {
    if (file.regular) actions.push(['relay','relay'],['editFile','editor'],['liveLogs','tail'],['viewFile','viewFile']);
    actions.push(['renameFile','renameFile'],['permissions','permissions'],['remove','removeFile']);
  }
  const choice = await modal('more',[el('pre','',path)],actions);
  if (choice === 'relay') return relay(tab,file);
  if (choice === 'editor') return editRemote(tab,file.name,() => refreshFiles(tab));
  if (choice === 'tail') return tailFile(tab,file.name);
  if (choice === 'copy') return call('copy',{ text:path });
  if (choice) await manage(tab,choice,file);
}

async function changeFolder(tab) {
  if (/[\x00-\x1f\x7f]/.test(tab.path)) return notify('invalid');
  const command = "cd -- '" + tab.path.replaceAll("'","'\"'\"'") + "'";
  if (await confirmAction('folderShell',tab.profile.name+'\n'+command,'execute'))
    await call('input',{ id:tab.id,text:command+'\r' });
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
  const upload = button('upload', () => tab.queue.pick(),'Upload');
  upload.disabled = !tab.entries;
  const table = el('table');
  const scroll = el('div','scroll',table);
  panel.replaceChildren(
    el('div','row',el('h3','grow',t('files')),button('close', () => toggleFiles(tab),'X','icon')),
    el('div','row',button('up', () => list('..'),'ArrowUp','icon'),path,
      button('refresh', () => list(path.value),'RefreshCw','icon')),
    el('div','row',filter,el('label','row',hidden,t('hidden'))),
    el('div','row',upload,button('newFile',async () => {
      const name = input('name');
      name.required = true;
      name.maxLength = 255;
      name.oninput = () => name.setCustomValidity(!name.value.trim() || name.value.includes('/') || ['.','..'].includes(name.value) ? t('invalid') : '');
      if (await modal('newFile',[name],[['cancel',''],['continue','yes','primary']],name,() => name.reportValidity()))
        editRemote(tab,name.value,() => refreshFiles(tab),true);
    },'FilePlus2','icon'),button('newFolder',() => manage(tab,'newFolder'),'FolderPlus','icon'),
      button('folderShell',() => changeFolder(tab),'Terminal','icon')),scroll);
  const queue = tab.queue.panel;
  tab.queue.update();
  if (tab.busy) {
    for (const control of panel.querySelectorAll('button,input')) control.disabled = true;
    const progress = el('progress');
    progress.id = 'meter';
    const amount = el('span','grow',tab.progressText || t('busy'));
    amount.id = 'amount';
    panel.append(progress,el('div','row',amount,button('cancel',() => call('cancel',{ id:tab.id }),'X')));
    panel.append(queue);
    return;
  }
  if (tab.error) panel.append(el('div','row',el('span','grow error',t(tab.error)),button('retry',tab.retry,'RotateCw')));
  if (tab.message) panel.append(el('p','accent',t(tab.message)));
  panel.append(queue);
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
    head.append(el('th'));
    head.lastChild.style.width = '64px';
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
        () => file.directory ? list(file.name) : tab.queue.pick(file.name),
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
      const extra = el('div','row');
      if (file.regular && !file.link) extra.append(button('editFile',() => editRemote(tab,file.name,() => refreshFiles(tab)),'Pencil','icon'));
      extra.append(button('more',() => fileMenu(tab,file),'Ellipsis','icon'));
      row.append(el('td','',extra));
      row.oncontextmenu = event => { event.preventDefault(); fileMenu(tab,file); };
      table.append(row);
    }
  }
  filter.oninput = () => { tab.filter = filter.value; draw(); };
  hidden.onchange = () => { tab.hidden = hidden.checked; draw(); };
  draw();
}
