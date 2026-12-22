import { available } from './privileges.js';
import { sessions,sessionPolicy } from './sessions.js';
import { sheet,choice,target,task,remote,approveProduction } from './workbench.js';
import { documentEditor, editRemote, tailFile } from './editor.js';
import { $, el, button, input, icon, t, date, state, call, notify, modal, confirmAction } from './ui.js';
import { fileKind,fileGlyph,EDIT_LIMIT } from './fileKinds.js';

const panel = $('#files');
let shown;
// Shows the current selection in the list on screen. Set by each render.
let reveal;
const receives = e => shown?.entries && !shown.busy && panel.contains(e.target) && e.dataTransfer.types.includes('Files');
window.addEventListener('dragover',e => {
  if (e.dataTransfer.types.includes('Files')) e.preventDefault();
  panel.classList.toggle('dropTarget',!!receives(e));
});
window.addEventListener('dragleave',e => { if (!e.relatedTarget) panel.classList.remove('dropTarget'); });
window.addEventListener('drop',e => {
  e.preventDefault();
  panel.classList.remove('dropTarget');
  if (shown?.entries && !shown.busy && panel.contains(e.target) && e.dataTransfer.files.length)
    window.chrome.webview.postMessageWithAdditionalObjects({dropTab:shown.id},[...e.dataTransfer.files]);
});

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
  tab.retry = () => operate(tab,op,args);
  // The list stays on screen while the server answers; the keyboard returns to it afterwards.
  tab.refocus ||= shown === tab && !!document.activeElement?.closest('#files table');
  if (shown === tab) showBusy(tab);
  let refresh = false;
  try {
    if (op === 'list') {
      const from = tab.path;
      const result = await call(op,{ id:tab.id,...args });
      tab.entries = result.entries;
      tab.path = result.path;
      if (from !== tab.path) {
        // Going up marks the folder just left, as file managers do.
        const parent = tab.path.replace(/\/$/,'')+'/';
        const left = from?.startsWith(parent) ? from.slice(parent.length).split('/')[0] : '';
        tab.picked = new Set(left ? [left] : []);
        tab.cursor = tab.anchor = left;
        tab.scroll = 0;
        tab.filter = '';
      }
    } else if (args.names) {
      while (args.names.length) {
        await call(op,{ id:tab.id,action:args.action,name:args.names[0],value:'' });
        const name = args.names.shift();
        tab.entries = tab.entries?.filter(file => file.name !== name);
      }
      refresh = true;
    } else {
      await call(op,{ id:tab.id,...args });
      refresh = true;
    }
  } catch (error) {
    // A folder that does not open leaves the previous list in place, with the reason below it.
    tab.error = error;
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
  const field = input(action,action === 'permissions' ? file.mode : name);
  const error = el('p','error');
  const result = modal(action,[field,error],[['cancel',''],['save','yes','primary']],field,() => {
    if (action === 'permissions' ? /^[0-7]{3}$/.test(field.value) :
      field.value.trim() && !['.','..'].includes(field.value) && !field.value.includes('/')) return true;
    error.textContent = t('invalid');
    return false;
  });
  // Renaming usually keeps the extension, so only the name is selected.
  if (action === 'renameFile') field.setSelectionRange(0,file.directory || name.lastIndexOf('.') < 1 ? name.length : name.lastIndexOf('.'));
  if (!await result) return;
  if (action === 'newFolder') name = field.value;
  else value = field.value;
  if (action === 'renameFile' && value === name) return;
  try { await approveProduction(tab); } catch { return; }
  await operate(tab,'manage',{ action,name,value });
  if (tab.error || action === 'permissions') return;
  choose(tab,action === 'newFolder' ? name : value);
}

async function removeFiles(tab,files) {
  if (!files.length || tab.busy) return;
  const names = files.slice(0,12).map(file => file.name+(file.directory && !file.link ? '/' : ''));
  if (files.length > names.length) names.push('… +'+(files.length-names.length));
  if (files.some(file => file.directory && !file.link)) names.push('',t('removeTree'));
  if (!await confirmAction('remove',names.join('\n'),'remove')) return;
  try { await approveProduction(tab); } catch { return; }
  await operate(tab,'manage',{ action:'removeFile',names:files.map(file => file.name) });
}

// Double click or Enter, as in MobaXterm: a folder opens, text goes to the editor, pictures and
// documents to the system's app, archives and other binary files to the Downloads folder.
async function openFile(tab,file) {
  if (tab.busy) return;
  if (file.link) {
    await operate(tab,'list',{ path:file.name });
    if (tab.error && !['disconnected','cancelled','connectionError'].includes(tab.error)) {
      tab.error = 'linkFile';
      tab.retry = null;
      if (shown === tab) render(tab);
    }
    return;
  }
  if (file.directory) return operate(tab,'list',{ path:file.name });
  if (!file.regular) return notify('specialFile');
  const kind = fileKind(file.name);
  if (kind === 'text') return file.size > EDIT_LIMIT ? unreadable(tab,file.name,'tooLarge') :
    editRemote(tab,file.name,() => refreshFiles(tab),false,error => unreadable(tab,file.name,error));
  if (kind === 'view') return tab.queue.fetch([file.name],true);
  return tab.queue.fetch([file.name]);
}

// The editor cannot show this file: say why and offer what works.
async function unreadable(tab,name,error) {
  const choice = await modal(error === 'notText' ? 'binaryFile' : 'largeFile',[el('strong','mono cut',name),el('p','hint',t(error))],
    [['cancel',''],...(error === 'tooLarge' ? [['showEnd','tail']] : []),['download','download','primary']]);
  if (choice === 'tail') tailFile(tab,name);
  if (choice === 'download') tab.queue.fetch([name]);
}

export async function openConfig(tab,path,name) {
  if (tab.busy) throw 'busy';
  await operate(tab,'list',{path});
  if (tab.error) throw tab.error;
  return editRemote(tab,name,() => refreshFiles(tab),false,error => unreadable(tab,name,error));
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

// A compact menu next to the pointer or the row's button, grouped like a file manager's:
// open, move, change, then delete apart. Arrow keys move, Escape closes.
function actionMenu(event,title,groups) {
  return new Promise(resolve => {
    document.querySelector('.context')?.remove();
    const anchor = event?.currentTarget instanceof Element ? event.currentTarget : null;
    const menu = el('div','context fileActions');
    menu.setAttribute('role','menu');
    menu.setAttribute('aria-label',title);
    let done = false;
    const finish = value => {
      if (done) return;
      done = true;
      menu.remove();
      anchor?.focus();
      resolve(value);
    };
    const heading = el('div','contextTitle mono',title);
    heading.title = title;
    menu.append(heading);
    for (const group of groups.filter(g => g.length)) {
      menu.append(el('div','contextRule'));
      for (const [label,value,glyph,style] of group) {
        const item = button(label,() => finish(value),glyph,style || '');
        item.setAttribute('role','menuitem');
        menu.append(item);
      }
    }
    document.body.append(menu);
    const items = [...menu.querySelectorAll('button')];
    const rect = anchor?.getBoundingClientRect();
    const x = event?.clientX || (rect ? rect.right - menu.offsetWidth : innerWidth/2);
    const y = event?.clientY || (rect ? rect.bottom + 4 : innerHeight/3);
    menu.style.left = Math.max(4,Math.min(innerWidth-menu.offsetWidth-6,x))+'px';
    menu.style.top = Math.max(4,Math.min(innerHeight-menu.offsetHeight-6,y))+'px';
    items[0]?.focus();
    menu.onfocusout = e => { if (!menu.contains(e.relatedTarget)) finish(''); };
    menu.onkeydown = e => {
      const at = items.indexOf(document.activeElement);
      if (e.key === 'Escape' || e.key === 'Tab') { e.preventDefault(); finish(''); }
      if (e.key === 'ArrowDown') { e.preventDefault(); items[(at+1) % items.length].focus(); }
      if (e.key === 'ArrowUp') { e.preventDefault(); items[(at-1+items.length) % items.length].focus(); }
    };
  });
}

async function fileMenu(tab,file,event) {
  if (!tab.picked?.has(file.name)) choose(tab,file.name);
  const files = picked(tab);
  const path = tab.path.replace(/\/$/,'') + '/' + file.name;
  if (files.length > 1) {
    const choice = await actionMenu(event,t('selected')+' '+files.length,
      [[['download','download','Download'],['copyPath','copy','Copy']],[['remove','remove','Trash2','danger']]]);
    if (choice === 'download') download(tab,files);
    if (choice === 'copy') call('copy',{ text:files.map(f => tab.path.replace(/\/$/,'')+'/'+f.name).join('\n') });
    if (choice === 'remove') removeFiles(tab,files);
    return;
  }
  const plain = !file.link && (file.regular || file.directory);
  const regular = file.regular && !file.link;
  const kind = fileKind(file.name);
  const open = [], move = [], change = [], danger = [];
  if (regular ? kind === 'text' || kind === 'view' : file.directory || file.link)
    open.push(['openFile','open',regular ? kind === 'text' ? 'Pencil' : 'ExternalLink' : 'FolderOpen']);
  if (regular && kind === 'text') {
    open.push(['showEnd','tail','ScrollText']);
    if (!sessionPolicy.disableTools && available(tab.profile) && /^\/etc\/.+\.(conf|ini|cfg|properties)$/.test(path))
      open.push(['sudoEdit','sudo','ShieldAlert']);
  }
  if (plain) move.push(['download','download','Download']);
  if (regular) move.push(['downloadAs','downloadAs','FolderDown'],['relay','relay','Send']);
  move.push(['copyPath','copy','Copy']);
  if (plain) {
    change.push(['renameFile','renameFile','TextCursorInput'],['permissions','permissions','LockKeyhole']);
    if (!sessionPolicy.disableTools) {
      if (regular && /\.zip$/i.test(file.name)) change.push(['unzip','unzip','PackageOpen']);
      else change.push(['zip','zip','FileArchive']);
    }
    danger.push(['remove','remove','Trash2','danger']);
  }
  const choice = await actionMenu(event,path,[open,move,change,danger]);
  if (choice === 'open') return openFile(tab,file);
  if (choice === 'download') return download(tab,[file]);
  if (choice === 'downloadAs') return tab.queue.pick(file.name);
  if (choice === 'remove') return removeFiles(tab,[file]);
  if (choice === 'sudo') return editSystemFile(tab,path,file.name,() => refreshFiles(tab));
  if (choice === 'zip' || choice === 'unzip') {
    if (!await confirmAction(choice,target(tab)+' · '+path,'continue')) return;
    const ui = sheet(tab,choice,'Archive',path);
    await task(ui)(async signal => {
      await approveProduction(tab);
      await remote(tab,{action:choice,name:path},signal);
      refreshFiles(tab);
      ui.content.append(el('div','resourceBody',t('saved')));
    },true);
    return;
  }
  if (choice === 'relay') return relay(tab,file);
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
  if (!tab.entries && !tab.busy) {
    render(tab);
    operate(tab,'list',{ path:tab.path });
  } else render(tab);
}

const picked = tab => (tab.entries || []).filter(file => tab.picked?.has(file.name));
// Links and special files are left where they are.
const transferable = file => !file.link && (file.regular || file.directory);

function download(tab,files) {
  const names = files.filter(transferable).map(file => file.name);
  if (names.length) tab.queue.fetch(names).catch(notify);
}

function choose(tab,name) {
  tab.picked = new Set([name]);
  tab.cursor = tab.anchor = name;
  if (shown === tab) reveal?.();
}

async function newFile(tab) {
  const name = input('name');
  name.required = true;
  name.maxLength = 255;
  name.oninput = () => name.setCustomValidity(!name.value.trim() || name.value.includes('/') || ['.','..'].includes(name.value) ? t('invalid') : '');
  if (await modal('newFile',[name],[['cancel',''],['continue','yes','primary']],name,() => name.reportValidity()))
    editRemote(tab,name.value,() => refreshFiles(tab),true);
}

async function terminalFolder(tab) {
  if (!tab.cwd) return notify('needOSC');
  operate(tab,'list',{ path:tab.cwd });
}

async function panelMenu(tab,event) {
  const choice = await actionMenu(event,t('files'),[[
    ['terminalFolder','cwd','FolderSync'],['folderShell','shell','Terminal']
  ],[
    ['twoPanels','twin','Columns2'],
    ...(available(tab.profile) && !sessionPolicy.disableTools ? [['sudoList','sudo','Shield']] : [])
  ]]);
  if (choice === 'cwd') terminalFolder(tab);
  if (choice === 'shell') changeFolder(tab);
  if (choice === 'twin') commander(tab);
  if (choice === 'sudo') systemFiles(tab);
}

// Sizes read like the rest of the app (KiB, MiB); the exact byte count stays in the tooltip.
function bytes(size) {
  if (!Number.isFinite(size)) return '';
  if (size < 1024) return size+' B';
  const units = ['KiB','MiB','GiB','TiB'];
  let value = size,unit = -1;
  do { value /= 1024; unit++; } while (value >= 1024 && unit < units.length-1);
  return value.toLocaleString(state.language,{ maximumFractionDigits:value < 10 ? 1 : 0 })+' '+units[unit];
}

function showBusy(tab) {
  if (panel.querySelector('.filesBusy')) return;
  for (const control of panel.querySelectorAll('.filesBar :is(button,input),.filesTools :is(button,input)'))
    if (!control.matches('.filesClose')) control.disabled = true;
  const scroll = panel.querySelector('.scroll');
  if (scroll) scroll.inert = true;
  const progress = el('progress');
  progress.id = 'meter';
  const amount = el('span','grow cut',tab.progressText || t('busy'));
  amount.id = 'amount';
  const bar = el('div','filesBusy',progress,el('div','row',amount,button('cancel',() => call('cancel',{ id:tab.id }),'X','mini')));
  panel.querySelector('.filesStatus').before(bar);
}

function render(tab) {
  const list = path => operate(tab,'list',{ path });
  tab.picked ??= new Set();
  const known = new Set((tab.entries || []).map(file => file.name));
  tab.picked = new Set([...tab.picked].filter(name => known.has(name)));
  const path = input('path',tab.path);
  path.className = 'mono grow';
  path.onkeydown = event => { if (event.key === 'Enter') list(path.value); };
  const filter = input('filename',tab.filter);
  filter.className = 'grow';
  filter.placeholder = t('filterShort');
  const hidden = button('hidden',() => { tab.hidden = !tab.hidden; showHidden(); draw(); },'Eye','icon');
  const showHidden = () => {
    hidden.replaceChildren(icon(tab.hidden ? 'Eye' : 'EyeOff'));
    hidden.setAttribute('aria-pressed',!!tab.hidden);
    hidden.classList.toggle('pressed',!!tab.hidden);
  };
  showHidden();
  const upload = button('upload',() => tab.queue.pick(),'Upload','icon');
  const get = button('download',() => download(tab,picked(tab)),'Download','icon');
  const remove = button('remove',() => removeFiles(tab,picked(tab).filter(transferable)),'Trash2','icon','Delete');
  const folder = button('newFolder',() => manage(tab,'newFolder'),'FolderPlus','icon');
  const file = button('newFile',() => newFile(tab),'FilePlus2','icon');
  const more = button('more',event => panelMenu(tab,event),'Ellipsis','icon');
  upload.disabled = folder.disabled = file.disabled = more.disabled = !tab.entries;
  const table = el('table');
  table.setAttribute('role','grid');
  table.setAttribute('aria-multiselectable','true');
  table.setAttribute('aria-label',t('files'));
  const scroll = el('div','scroll',table);
  scroll.onscroll = () => { if (scroll.isConnected) tab.scroll = scroll.scrollTop; };
  const status = el('div','filesStatus');
  const queue = tab.queue.panel;
  tab.queue.update();
  panel.replaceChildren(
    el('div','row filesBar',button('up',() => list('..'),'ArrowUp','icon','Backspace'),path,
      button('refresh',() => list(path.value),'RefreshCw','icon'),button('close',() => toggleFiles(tab),'X','icon filesClose')),
    el('div','row filesTools',el('div','toolGroup',upload,get,remove),el('div','toolGroup',folder,file),filter,el('div','toolGroup',hidden,more)),
    scroll);
  if (tab.error) {
    const line = el('div','row filesError',el('span','grow error',t(tab.error)));
    if (tab.retry) line.append(button('retry',tab.retry,'RotateCw','mini'));
    line.append(button('close',() => { tab.error = null; line.remove(); },'X','icon'));
    panel.append(line);
  }
  panel.append(status,queue);

  let rows = [];
  const nodes = new Map();
  function mark(focus) {
    for (const [name,row] of nodes) {
      const on = tab.picked.has(name);
      if (row.classList.contains('picked') !== on) {
        row.classList.toggle('picked',on);
        row.setAttribute('aria-selected',on);
      }
      if (row.tabIndex !== -1) row.tabIndex = -1;
    }
    const current = nodes.get(tab.cursor) || nodes.values().next().value;
    if (current) {
      current.tabIndex = 0;
      if (focus) { current.focus({ preventScroll:true }); current.scrollIntoView({ block:'nearest' }); }
    }
    const files = picked(tab);
    get.disabled = !files.some(transferable);
    remove.disabled = !files.some(transferable);
    const size = files.reduce((sum,f) => sum+(f.regular && !f.link ? f.size : 0),0);
    status.textContent = files.length ? t('selected')+' '+files.length+(size ? ' · '+bytes(size) : '')
      : t('items')+' '+rows.length+' · '+t('filesHint');
    status.title = t('filesHintFull');
  }
  // Click selects one, Ctrl adds or removes one, Shift takes the range from the last plain click.
  function pickRow(name,event,focus = true) {
    if (event.shiftKey) {
      const names = rows.map(f => f.name);
      const from = Math.max(0,names.indexOf(tab.anchor)), to = names.indexOf(name);
      const range = names.slice(Math.min(from,to),Math.max(from,to)+1);
      tab.picked = new Set(event.ctrlKey || event.metaKey ? [...tab.picked,...range] : range);
    } else if (event.ctrlKey || event.metaKey) {
      tab.picked.has(name) ? tab.picked.delete(name) : tab.picked.add(name);
      tab.anchor = name;
    } else {
      tab.picked = new Set([name]);
      tab.anchor = name;
    }
    tab.cursor = name;
    mark(focus);
  }
  table.onkeydown = event => {
    const at = rows.findIndex(f => f.name === tab.cursor);
    const current = rows[at];
    const command = event.ctrlKey || event.metaKey;
    const page = Math.max(1,Math.floor(scroll.clientHeight/30)-1);
    const step = { ArrowDown:1,ArrowUp:-1,PageDown:page,PageUp:-page,Home:-rows.length,End:rows.length }[event.key];
    if (!event.target.closest('tr[data-name]')) return;
    if (step && rows.length) {
      const next = rows[Math.max(0,Math.min(rows.length-1,at < 0 ? 0 : at+step))].name;
      if (command && !event.shiftKey) { tab.cursor = next; mark(true); }
      else pickRow(next,{ shiftKey:event.shiftKey });
    } else if (command && event.code === 'KeyA') {
      tab.picked = new Set(rows.map(f => f.name));
      mark();
    } else if (event.key === ' ' && current) pickRow(current.name,{ ctrlKey:true });
    else if (event.key === 'Enter' && current && event.target.tagName !== 'BUTTON') openFile(tab,current);
    else if (event.key === 'Backspace') list('..');
    else if (event.key === 'Delete') removeFiles(tab,picked(tab).filter(transferable));
    else if (event.key === 'F2' && current && transferable(current)) manage(tab,'renameFile',current);
    else if (event.key === 'Escape' && tab.picked.size) { tab.picked = new Set(); mark(); }
    else if ((event.key === 'ContextMenu' || event.shiftKey && event.key === 'F10') && current)
      fileMenu(tab,current,{ currentTarget:nodes.get(current.name) });
    else return;
    event.preventDefault();
    event.stopPropagation();
  };
  function draw() {
    const columns = ['name','size'];
    if (panel.clientWidth > 440) columns.push('modified');
    if (panel.clientWidth > 600) columns.push('mode','owner');
    const head = el('tr');
    const sort = tab.sort || 'name';
    for (const key of columns) {
      const header = el('th',key === 'size' ? 'size' : '',button(key,() => {
        tab.descending = sort === key && !tab.descending;
        tab.sort = key;
        draw();
      }));
      if (sort === key) {
        header.firstChild.append(icon(tab.descending ? 'ChevronDown' : 'ChevronUp'));
        header.setAttribute('aria-sort',tab.descending ? 'descending' : 'ascending');
      }
      if (key === 'size') header.style.width = '84px';
      if (key === 'modified') header.style.width = '150px';
      if (['mode','owner'].includes(key)) header.style.width = '60px';
      head.append(header);
    }
    head.append(el('th'));
    head.lastChild.style.width = '34px';
    nodes.clear();
    rows = (tab.entries || []).filter(f => (tab.hidden || !f.name.startsWith('.')) &&
      f.name.toLowerCase().includes(filter.value.toLowerCase()));
    // Files hidden by the filter cannot stay selected, or an action would reach what is not on screen.
    const visible = new Set(rows.map(f => f.name));
    tab.picked = new Set([...tab.picked].filter(name => visible.has(name)));
    rows.sort((a,b) => {
      const order = typeof a[sort] === 'number' ? a[sort] - b[sort] : a[sort].localeCompare(b[sort],state.language);
      return Number(b.directory)-Number(a.directory) || (tab.descending ? -order : order);
    });
    const body = [];
    if (!rows.length && tab.entries) {
      const empty = el('td','hint',t('emptyFolder'));
      empty.colSpan = columns.length+1;
      body.push(el('tr','',empty));
    }
    for (const f of rows) {
      const row = el('tr',[f.directory && 'folder',f.name.startsWith('.') && 'dim'].filter(Boolean).join(' '),el('td','fileName',icon(fileGlyph(f)),el('span','cut',f.name)));
      row.dataset.name = f.name;
      row.title = f.link ? f.name+' · '+t('link') : f.name;
      row.tabIndex = -1;
      row.setAttribute('aria-selected','false');
      for (const key of columns.slice(1)) {
        if (key === 'size') {
          const cell = el('td','size',f.directory || f.link ? '' : bytes(f.size));
          if (!f.directory) cell.title = f.size.toLocaleString(state.language)+' B';
          row.append(cell);
          continue;
        }
        row.append(el('td','meta',key === 'modified' ? date(f.modified) : String(f[key])));
      }
      const actions = button('more',event => { event.stopPropagation(); fileMenu(tab,f,event); },'Ellipsis','icon rowMore');
      actions.tabIndex = -1;
      row.append(el('td','',actions));
      row.onclick = event => pickRow(f.name,event);
      row.ondblclick = event => { if (!event.target.closest('button') && !event.ctrlKey && !event.shiftKey && !event.metaKey) openFile(tab,f); };
      row.oncontextmenu = event => { event.preventDefault(); fileMenu(tab,f,event); };
      nodes.set(f.name,row);
      body.push(row);
    }
    table.replaceChildren(head,...body);
    mark();
  }
  filter.oninput = () => { tab.filter = filter.value; draw(); };
  filter.onkeydown = event => { if (event.key === 'ArrowDown' && rows.length) { event.preventDefault(); pickRow(rows[0].name,{}); } };
  reveal = () => mark(true);
  draw();
  scroll.scrollTop = tab.scroll || 0;
  if (tab.busy) return showBusy(tab);
  if (tab.refocus && !document.querySelector('dialog[open]')) mark(true);
  tab.refocus = false;
}

export function commander(tab) {
  const peers = sessions().filter(t => t !== tab && t.files && t.status === 'connected');
  if (!peers.length) return notify('noSecond');
  const ui = sheet(tab,'twoPanels','Columns2');
  const peer = choice('twoPanels',peers.map(t => [t.id,target(t)]));
  const selected = new Map();
  const perform = task(ui);
  const panes = el('div','twin');
  const filter = input('filename');
  const other = () => peers.find(t => t.id === peer.value);
  ui.content.append(panes);
  ui.toolbar.append(peer,filter,button('refresh',() => load(),'RefreshCw','icon'));
  function render() {
    panes.replaceChildren();
    for (const s of [tab,other()]) {
      const side = el('div','remotePane',el('strong','mono',target(s)),el('small','hint',s.path));
      side.append(button('up',() => load(s,'..'),'ArrowUp'));
      for (const f of (s.entries || []).filter(f => !f.link && (f.directory || f.regular) && f.name.toLowerCase().includes(filter.value.toLowerCase()))) {
        const item = button(f.name,() => {
          if (f.directory) return load(s,f.name);
          selected.set(s,f);
          for (const n of side.querySelectorAll('button')) n.classList.toggle('chosen',n === item);
        },f.directory ? 'Folder' : 'File');
        item.replaceChildren(item.firstChild,el('span','cut grow',f.name),el('small','hint',f.directory ? '' : String(f.size)));
        item.classList.toggle('chosen',selected.get(s) === f);
        side.append(item);
      }
      panes.append(side);
    }
  }
  function load(source,path) {
    return perform(async signal => {
      for (const s of source ? [source] : [tab,other()]) {
        if (s.busy) throw 'busy';
        selected.delete(s);
        const abort = () => call('cancel',{id:s.id});
        signal.addEventListener('abort',abort);
        try { await operate(s,'list',{path:path || s.path}); }
        finally { signal.removeEventListener('abort',abort); }
        if (signal.aborted) return;
        if (s.error) throw s.error;
      }
      render();
    });
  }
  async function copy(a,b,missing) {
    if (!a.entries || !b.entries) return;
    const names = new Set(b.entries.map(f => f.name));
    const batch = missing ? a.entries.filter(f => f.regular && !f.link && !names.has(f.name)) : [selected.get(a)].filter(Boolean);
    if (!batch.length) return ui.message(t('nothing'),'hint');
    const summary = [target(b)+' '+b.path,batch.length+' · '+batch.reduce((n,f)=>n+f.size,0)+' B',...batch.slice(0,100).map(f=>f.name)];
    if (!await confirmAction('relay',summary.join('\n'),'continue')) return;
    let ok = false;
    await perform(async signal => {
      await approveProduction(b);
      const stop = () => call('cancel',{id:a.id});
      signal.addEventListener('abort',stop);
      try {
        for (const f of batch) {
          if (signal.aborted) throw 'cancelled';
          ui.heading.textContent = t('relay')+' · '+f.name;
          await call('relay',{id:a.id,folder:a.path,name:f.name,destination:b.id,targetFolder:b.path,newName:f.name});
        }
        ok = true;
      } finally { signal.removeEventListener('abort',stop); ui.heading.textContent = t('twoPanels'); }
    },true);
    if (ok) load(b);
  }
  async function compare() {
    const pair = [tab,other()];
    if (!pair.every(s => selected.has(s))) return ui.message(t('nothing'),'hint');
    await perform(async signal => {
      const files = await Promise.all(pair.map(s => call('readDocument',{id:s.id,name:selected.get(s).name,folder:s.path,tail:false})));
      if (signal.aborted) return;
      const view = sheet(tab,'compareEdits','GitCompare');
      const [a,b] = files.map(f => f.text.split('\n'));
      const diff = el('div','resourceBody');
      view.content.append(diff);
      const changes = [];
      for (let i=0;i<Math.max(a.length,b.length);i++) if (a[i] !== b[i]) changes.push(i);
      let page = 0;
      const more = button('showMore',draw,'ChevronDown');
      function draw() {
        for (const i of changes.slice(page,page+100)) diff.append(el('div','changePair',
          el('pre','error','− '+(i+1)+'  '+(a[i] ?? '')),el('pre','accent','+ '+(i+1)+'  '+(b[i] ?? ''))));
        page += 100;
        more.hidden = page >= changes.length;
      }
      view.bottom.append(el('strong','grow',changes.length+' · '+t('lines')),more);
      draw();
    });
  }
  peer.onchange = () => load();
  filter.oninput = render;
  ui.bottom.append(button('relay',() => copy(tab,other()),'ArrowRight'),button('relay',() => copy(other(),tab),'ArrowLeft'),
    button('mirror',() => copy(tab,other(),true),'FolderSync'),button('compareEdits',compare,'GitCompare'));
  load();
}

async function editSystemFile(tab,path,name,refresh) {
  if (!await confirmAction('sudoEdit',target(tab)+' · '+path+' · sudo','continue')) return;
  return documentEditor(tab,{name,title:'sudo · '+path,config:true,
    load:async signal => JSON.parse((await remote(tab,{action:'sudoRead',name:path},signal)).text),
    write:async (value,snapshot) => {
      await approveProduction(tab);
      const result = await remote(tab,{action:'sudoWrite',name:path,value,revision:snapshot.revision});
      refresh();
      return JSON.parse(result.text);
    }});
}

export function systemFiles(tab) {
  const ui = sheet(tab,'sudoList','Shield');
  const run = task(ui);
  const folder = input('directory','/etc');
  const filter = input('filename');
  const list = el('div','serviceList');
  const up = button('up',() => load(path.slice(0,path.lastIndexOf('/'))),'ArrowUp','icon');
  const more = button('showMore',() => {limit += 100; draw();},'ChevronDown');
  let path = '',rows = [],limit = 100;
  folder.className = 'grow mono';
  folder.onkeydown = e => { if (e.key === 'Enter') load(folder.value); };
  filter.oninput = () => { limit = 100; draw(); };
  ui.toolbar.append(up,folder,button('refresh',() => load(folder.value),'RefreshCw','icon'),filter);
  ui.content.append(el('p','auditNote hint',t('sudoFilesHint')),list);
  for (const root of ['/etc','/srv','/opt']) ui.bottom.append(button(root,() => load(root),'Folder'));
  function load(next) {
    const destination = next.trim().replace(/\/+$/,'');
    if (!/^\/(etc|opt|srv)(\/|$)/.test(destination) || destination.split('/').includes('..'))
      return ui.message(t('invalid'));
    return run(async signal => {
      const result = await remote(tab,{action:'sudoList',name:destination},signal);
      if (signal.aborted) return;
      rows = JSON.parse(result.text);
      path = folder.value = destination;
      filter.value = '';
      limit = 100;
      draw();
    });
  }
  function draw() {
    up.disabled = path.lastIndexOf('/') <= 0;
    list.replaceChildren();
    const matches = rows.filter(row => row.name.toLowerCase().includes(filter.value.toLowerCase()));
    for (const row of matches.slice(0,limit)) {
      const full = path+'/'+row.name;
      const item = el('div','serviceRow',icon(row.directory ? 'Folder' : 'File'),
        el('strong','cut grow',row.name),el('small','mono',row.mode+' · '+row.uid+':'+row.gid));
      item.title = full;
      if (row.directory) item.append(button('open',() => load(full),'ChevronRight','icon'));
      if (row.editable) item.append(button('sudoEdit',() => editSystemFile(tab,full,row.name,() => load(path)),'Pencil','icon'));
      if (row.change) item.append(button('sudoMode',() => permissions(full,row),'Shield','icon'));
      list.append(item);
    }
    if (matches.length > limit) list.append(more);
    if (!matches.length) list.append(el('p','hint',t('nothing')));
  }
  async function permissions(name,row) {
    const uid = input('owner',row.uid);
    const gid = input('sudoGroup',row.gid);
    const mode = input('mode',row.mode);
    uid.required = gid.required = mode.required = true;
    uid.pattern = gid.pattern = '[0-9]{1,10}';
    mode.pattern = '[46][0246][04]';
    const form = [uid,gid,mode].map(node => el('label','',node.placeholder,node));
    if (!await modal('sudoMode',[el('pre','mono',name),...form,el('small','hint',t('sudoModeHint'))],
      [['cancel',''],['continue','ok','primary']],mode,() => [uid,gid,mode].every(n => n.reportValidity()))) return;
    const change = {uid:Number(uid.value),gid:Number(gid.value),mode:mode.value};
    const text = [target(tab),name,row.mode+' '+row.uid+':'+row.gid+' → '+change.mode+' '+change.uid+':'+change.gid].join('\n');
    if (!await confirmAction('sudoMode',text,'execute')) return;
    let changed = false;
    await run(async signal => {
      await approveProduction(tab);
      await remote(tab,{action:'sudoMode',name,value:JSON.stringify(change),revision:row.revision},signal);
      changed = true;
    },true);
    if (changed) load(path);
  }
  load('/etc');
}
