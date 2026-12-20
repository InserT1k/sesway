import { available } from './privileges.js';
import { sessions,sessionPolicy } from './sessions.js';
import { sheet,choice,target,task,remote,approveProduction } from './workbench.js';
import { documentEditor, editRemote, tailFile } from './editor.js';
import { $, el, button, input, icon, t, date, state, call, notify, modal, confirmAction } from './ui.js';

const panel = $('#files');
let shown;
window.addEventListener('dragover',e => { if (e.dataTransfer.types.includes('Files')) e.preventDefault(); });
window.addEventListener('drop',e => {
  e.preventDefault();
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
  const path = tab.path.replace(/\/$/,'') + '/' + file.name;
  const plain = !file.link && (file.regular || file.directory);
  const regular = file.regular && !file.link;
  const open = [], move = [['copyPath','copy','Copy']], change = [], danger = [];
  if (regular) {
    open.push(['editFile','editor','Pencil'],['viewFile','viewFile','Eye'],['liveLogs','tail','ScrollText']);
    if (!sessionPolicy.disableTools && available(tab.profile) && /^\/etc\/.+\.(conf|ini|cfg|properties)$/.test(path))
      open.push(['sudoEdit','sudo','ShieldAlert']);
    move.push(['relay','relay','Send']);
  }
  if (plain) {
    change.push(['renameFile','renameFile','TextCursorInput'],['permissions','permissions','LockKeyhole'],['zip','zip','FileArchive']);
    if (regular && /\.zip$/i.test(file.name)) change.push(['unzip','unzip','PackageOpen']);
    danger.push(['remove','removeFile','Trash2','danger']);
  }
  const choice = await actionMenu(event,path,[open,move,change,danger]);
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

// Sizes read like the rest of the app (KiB, MiB); the exact byte count stays in the tooltip.
function bytes(size) {
  if (!Number.isFinite(size)) return '';
  if (size < 1024) return size+' B';
  const units = ['KiB','MiB','GiB','TiB'];
  let value = size,unit = -1;
  do { value /= 1024; unit++; } while (value >= 1024 && unit < units.length-1);
  return value.toLocaleString(state.language,{ maximumFractionDigits:value < 10 ? 1 : 0 })+' '+units[unit];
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
    el('div','row',el('h3','grow',t('files')),...(available(tab.profile) && !sessionPolicy.disableTools ? [button('sudoList',() => systemFiles(tab),'Shield','icon')] : []),button('close', () => toggleFiles(tab),'X','icon')),
    el('div','row',button('up', () => list('..'),'ArrowUp','icon'),path,
      button('refresh', () => list(path.value),'RefreshCw','icon')),
    el('div','row',filter,el('label','row',hidden,t('hidden'))),
    el('div','row fileActions',upload,el('span','grow'),button('newFile',async () => {
      const name = input('name');
      name.required = true;
      name.maxLength = 255;
      name.oninput = () => name.setCustomValidity(!name.value.trim() || name.value.includes('/') || ['.','..'].includes(name.value) ? t('invalid') : '');
      if (await modal('newFile',[name],[['cancel',''],['continue','yes','primary']],name,() => name.reportValidity()))
        editRemote(tab,name.value,() => refreshFiles(tab),true);
    },'FilePlus2','icon'),button('newFolder',() => manage(tab,'newFolder'),'FolderPlus','icon'),
      button('twoPanels',() => commander(tab),'Columns2','icon'),
      button('terminalFolder',async () => {
        if (!tab.cwd) return notify('needOSC');
        if (await confirmAction('terminalFolder',tab.cwd,'continue')) list(tab.cwd);
      },'FolderSync','icon'),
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
        if (key === 'size') {
          const cell = el('td','size',file.directory ? '' : bytes(file.size));
          if (!file.directory) cell.title = file.size.toLocaleString(state.language)+' B';
          row.append(cell);
          continue;
        }
        const text = key === 'modified' ? date(file.modified) : Number.isInteger(file[key])
          ? file[key].toLocaleString(state.language) : file[key];
        row.append(el('td','',text));
      }
      const extra = el('div','row');
      if (file.regular && !file.link) extra.append(button('editFile',() => editRemote(tab,file.name,() => refreshFiles(tab)),'Pencil','icon'));
      extra.append(button('more',event => fileMenu(tab,file,event),'Ellipsis','icon'));
      row.append(el('td','',extra));
      row.oncontextmenu = event => { event.preventDefault(); fileMenu(tab,file,event); };
      table.append(row);
    }
  }
  filter.oninput = () => { tab.filter = filter.value; draw(); };
  hidden.onchange = () => { tab.hidden = hidden.checked; draw(); };
  draw();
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
