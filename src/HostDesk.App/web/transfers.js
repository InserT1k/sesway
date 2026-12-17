import { el, button, call, input, modal, t } from './ui.js';

export function transfers(tab, refresh) {
  const jobs = new Map();
  const panel = el('details','transfers',el('summary','',t('queue')));
  panel.hidden = true;
  panel.open = true;
  let prompts = Promise.resolve();

  function control(job, action) {
    return call('control',{ id:tab.id,job:job.key,action });
  }

  async function conflict(job) {
    const name = input('name',job.name);
    const choice = await modal('fileConflict',[el('pre','',job.name),name],
      [['skip',''],['renameFile','rename'],['replaceFile','replace','danger']]);
    if (choice === 'rename' && name.value.trim() && name.value !== job.name) {
      job.name = name.value;
      return true;
    }
    job.replace = choice === 'replace';
    return job.replace;
  }

  function draw(job) {
    const buttons = el('div','row');
    const label = (job.upload ? '↑ ' : '↓ ') + job.name;
    job.amount = el('span','cut',job.amount?.textContent || '');
    job.bar = el('progress');
    job.row.replaceChildren(el('div','row',el('span','grow cut mono',label),job.amount,buttons),job.bar);
    if (job.finished) {
      job.bar.hidden = true;
      job.amount.textContent = t(job.finished);
      if (job.finished !== 'done') {
        job.amount.classList.add('error');
        buttons.append(button('retry',() => run(job),'RotateCw','icon'));
      }
      buttons.append(button('close',() => {
        control(job,'dismiss');
        job.row.remove();
        jobs.delete(job.key);
        panel.hidden = jobs.size === 0;
      },'X','icon'));
    } else {
      job.amount.textContent = t(job.paused ? 'paused' : 'pending');
      buttons.append(button(job.paused ? 'resume' : 'pause',async () => {
        await control(job,job.paused ? 'resume' : 'pause');
        job.paused = !job.paused;
        draw(job);
      },job.paused ? 'Play' : 'Pause','icon'),button('cancel',() => control(job,'cancel'),'X','icon'));
    }
  }

  function progress({ job:key, done, total }) {
    const job = jobs.get(key);
    if (!job || job.finished || job.paused) return;
    const speed = done / Math.max(.001,(performance.now()-job.start)/1000);
    const eta = speed ? Math.ceil((total-done)/speed) : 0;
    const ratio = total ? done/total : 0;
    job.amount.textContent = Math.floor(100*ratio)+'% · '+Math.round(speed/1024)+' '+t('speed')+' · '+eta+' s';
    job.bar.value = ratio;
  }

  async function run(job) {
    job.finished = null;
    job.paused = false;
    job.start = performance.now();
    draw(job);
    try {
      await call('transfer',{ id:tab.id,job:job.key,name:job.name,replace:job.replace });
      job.finished = 'done';
      if (job.upload) refresh();
    } catch (error) {
      job.finished = error;
      if (error === 'exists' && job.upload) {
        prompts = prompts.then(() => panel.isConnected && conflict(job));
        if (await prompts) return run(job);
        job.finished = 'cancelled';
      }
    }
    job.replace = false;
    draw(job);
  }

  async function pick(name) {
    const batch = await call('pickTransfer',{ id:tab.id,name });
    if (!panel.isConnected) return;
    panel.hidden = false;
    for (const item of batch) {
      const job = { ...item,upload:!name,row:el('div'),replace:false };
      jobs.set(item.key,job);
      panel.append(job.row);
      run(job);
    }
  }

  return { panel,progress,pick };
}
