import { approveProduction,target } from './workbench.js';
import { confirmAction, el, button, call, icon, input, modal, notify, t } from './ui.js';

function size(bytes) {
  if (bytes < 1024) return bytes+' B';
  const unit = bytes >= 1073741824 ? 3 : bytes >= 1048576 ? 2 : 1;
  return (bytes/1024**unit).toFixed(1)+' '+['','KiB','MiB','GiB'][unit];
}

// Jobs belong to the live connection. The SFTP panel can be detached and reattached
// without interrupting transfers or moving focus away from the active terminal.
export function transfers(tab, refresh) {
  const jobs = new Map();
  const counter = el('span','hint');
  const badge = el('small','queueBadge');
  const header = el('summary','',icon('ArrowDownUp'),el('strong','grow'),counter,icon('ChevronDown'));
  const items = el('div','queueItems');
  const clear = button('clearDone',() => {
    for (const job of jobs.values()) if (job.finished === 'done') remove(job);
    update();
    header.focus();
  },'CheckCheck','link');
  const panel = el('details','transfers',header,items,clear);
  let disposed = false;
  panel.open = true;
  update();

  function update() {
    let active = 0,failed = 0,done = 0;
    for (const job of jobs.values()) {
      if (!job.finished) active++;
      else if (job.finished === 'done') done++;
      else if (job.finished !== 'cancelled') failed++;
    }
    panel.hidden = jobs.size === 0;
    clear.hidden = done === 0;
    header.querySelector('strong').textContent = t('queue');
    counter.textContent = [active ? '↕ '+active : '',failed ? '! '+failed : '',done ? '✓ '+done : ''].filter(Boolean).join('   ') || String(jobs.size);
    counter.className = failed ? 'warning' : active ? 'accent' : 'hint';
    badge.hidden = !active && !failed;
    badge.textContent = failed ? '! '+failed : String(active);
    badge.classList.toggle('warning',!!failed);
    badge.title = t('queue')+' · '+counter.textContent;
  }

  function control(job, action) {
    return call('control',{ id:tab.id,job:job.key,action });
  }

  function remove(job) {
    control(job,'dismiss');
    job.row.remove();
    jobs.delete(job.key);
  }

  async function resolve(job) {
    const name = input('name',job.name);
    const choice = await modal('fileConflict',[el('pre','',job.folder+' / '+job.name),name],
      [['cancel',''],['renameFile','rename'],['replaceFile','replace','danger']]);
    if (disposed || !jobs.has(job.key)) return;
    if (choice === 'rename' && name.value.trim() && name.value !== job.name && !name.value.includes('/')) {
      job.name = name.value;
      return run(job);
    }
    if (choice === 'replace') { try { await approveProduction(tab); } catch { return; } return run(job,true); }
  }

  function draw(job) {
    if (disposed) return;
    const buttons = el('div','row');
    const label = el('span','grow cut mono',job.local || job.name);
    label.title = job.folder+' / '+job.name;
    const direction = icon(job.upload ? 'ArrowUp' : 'ArrowDown');
    direction.setAttribute('aria-label',t(job.upload ? 'upload' : 'download'));
    job.amount = el('small','transferState');
    job.bar = el('progress');
    job.bar.setAttribute('aria-label',job.name);
    job.row.replaceChildren(el('div','row',direction,label,buttons),job.amount,job.bar);
    job.row.classList.toggle('finished',job.finished === 'done');
    if (job.finished) {
      job.bar.hidden = true;
      job.amount.textContent = job.finished !== 'done' ? t(job.finished) : job.upload || !job.direct ? t('done')
        : (job.open ? t('openedFile') : t('inDownloads'))+(job.skipped ? ' · '+t('skippedLinks')+' '+job.skipped : '');
      // One line is enough for a file that has arrived.
      if (job.finished === 'done') buttons.before(job.amount);
      else {
        if (job.finished !== 'cancelled') job.amount.classList.add('warning');
        if (job.finished === 'exists' && job.upload)
          buttons.append(button('resolveFile',() => resolve(job),'Pencil','mini'));
        else buttons.append(button('retry',() => run(job),'RotateCw','icon'));
      }
      if (job.finished === 'done' && !job.upload && !job.open)
        buttons.append(button('revealFile',() => call('savedFile',{ id:tab.id,job:job.key,action:'reveal' }).catch(notify),'FolderOpen','icon'));
      buttons.append(button('close',() => { remove(job); update(); header.focus(); },'X','icon'));
    } else {
      job.amount.textContent = t(job.paused ? 'paused' : 'pending');
      if (job.total) job.bar.value = job.done/job.total;
      buttons.append(button(job.paused ? 'resume' : 'pause',async event => {
        event.currentTarget.disabled = true;
        await control(job,job.paused ? 'resume' : 'pause');
        if (job.finished || disposed) return;
        job.paused = !job.paused;
        if (job.paused) job.pausedAt = performance.now();
        else if (job.start) job.start += performance.now()-job.pausedAt;
        draw(job);
        if (panel.isConnected) job.row.querySelector('button')?.focus({ preventScroll:true });
      },job.paused ? 'Play' : 'Pause','icon'),button('cancel',() => control(job,'cancel'),'X','icon'));
    }
    update();
  }

  function progress({ job:key, done, total }) {
    const job = jobs.get(key);
    if (!job || disposed || job.finished || job.paused) return;
    job.start ??= performance.now();
    job.done = done;
    job.total = total;
    if (!total) { job.amount.textContent = t('busy'); return; }
    const speed = done / Math.max(.001,(performance.now()-job.start)/1000);
    const eta = speed ? Math.ceil((total-done)/speed) : 0;
    const ratio = Math.min(1,done/total);
    job.amount.textContent = Math.floor(100*ratio)+'% · '+size(done)+' / '+size(total)+
      (speed ? ' · '+size(speed)+'/s · '+Math.max(0,eta)+' s' : '');
    job.bar.value = ratio;
  }

  async function run(job,replace = false) {
    if (disposed) return;
    job.finished = job.start = null;
    job.done = job.total = 0;
    job.paused = false;
    draw(job);
    try {
      job.skipped = await call('transfer',{ id:tab.id,job:job.key,name:job.name,replace });
      if (job.open && !disposed) await call('savedFile',{ id:tab.id,job:job.key,action:'open' });
      job.finished = 'done';
      if (job.upload && !disposed && tab.path === job.folder) refresh();
    } catch (error) { job.finished = error; }
    draw(job);
  }

  async function pick(name) {
    const folder = tab.path;
    const batch = await call('pickTransfer',{ id:tab.id,name });
    enqueue(batch,name,folder);
  }
  // Without a dialog: to the Downloads folder, or with "open" to the system's app once it arrives.
  async function fetch(names,open = false) {
    const folder = tab.path;
    enqueue(await call('download',{ id:tab.id,names,open }),true,folder,{ direct:true,open });
  }
  function enqueue(batch,name,folder,extra = {}) {
    if (disposed) return;
    if (!jobs.size) panel.open = true;
    for (const item of batch) {
      const job = { ...item,...extra,folder,upload:!name,row:el('div','queueItem') };
      jobs.set(item.key,job);
      items.prepend(job.row);
      run(job);
    }
    items.scrollTop = 0;
  }

  return { panel,badge,progress,pick,fetch,update,active:() => [...jobs.values()].filter(job => !job.finished).length,async dropped(batch) {
    const folder = tab.path;
    if (await confirmAction('upload',target(tab)+' '+folder+'\n'+batch.map(f => f.name).join('\n'),'continue'))
      enqueue(batch,null,folder);
    else for (const job of batch) control(job,'dismiss');
  },dispose() {
    disposed = true;
    panel.remove();
    jobs.clear();
  } };
}
