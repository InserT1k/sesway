import { el,button,input,t,call,confirmAction,modal } from './ui.js';
import { sheet,choice,target,approveProduction } from './workbench.js';
import { logs } from './liveLogs.js';

const syntax = {
  'text/plain':'Text','shell':'Shell','powershell':'PowerShell','application/json':'JSON','yaml':'YAML',
  properties:'INI / ENV',toml:'TOML',nginx:'nginx',dockerfile:'Dockerfile',javascript:'JavaScript',
  'text/typescript':'TypeScript',python:'Python',sql:'SQL',xml:'XML',htmlmixed:'HTML',css:'CSS',
  'text/x-csharp':'C#','text/x-c++src':'C++','text/x-java':'Java',go:'Go',rust:'Rust',ruby:'Ruby',perl:'Perl',
  markdown:'Markdown',diff:'Diff'
};

function detect(name,text) {
  const lower = name.toLowerCase();
  if (/^dockerfile(\.|$)/.test(lower)) return 'dockerfile';
  if (lower.includes('nginx')) return 'nginx';
  if (/^#!.*\b(bash|sh|zsh)\b/.test(text)) return 'shell';
  return ({
    sh:'shell',bash:'shell',zsh:'shell',ps1:'powershell',json:'application/json',yml:'yaml',
    js:'javascript',mjs:'javascript',ts:'text/typescript',py:'python',conf:'properties',ini:'properties',
    env:'properties',cfg:'properties',sql:'sql',md:'markdown',htm:'htmlmixed',html:'htmlmixed',cs:'text/x-csharp',
    cpp:'text/x-c++src',java:'text/x-java',rs:'rust',pl:'perl',rb:'ruby'
  })[lower.split('.').pop()] || (Object.hasOwn(syntax,lower.split('.').pop()) ? lower.split('.').pop() : 'text/plain');
}

const prefs = { size:14,tab:2,wrap:false,numbers:true,spaces:true,brackets:false };
try { Object.assign(prefs,JSON.parse(localStorage.getItem('editorPrefs') || '{}')); } catch { }

export async function documentEditor(tab,{ name,title,load,write,create = false,composer = false,config = false }) {
  const ui = sheet(tab,composer ? 'compose' : config ? 'editConfig' : 'editFile','FileCode2',title);
  const box = el('div','editorBox');
  const status = el('span','grow cut');
  const mode = choice('languageMode',Object.entries(syntax));
  const eol = choice('lineBreak',['LF','CRLF']);
  const tools = el('div','workTools editorOptions');
  const find = el('div','workTools findRow');
  tools.hidden = find.hidden = true;
  const query = input('findText');
  const replacement = input('replaceText');
  const count = el('small','hint');
  const exact = input('case','','checkbox');
  const backup = input('backupBeforeSave','','checkbox');
  backup.checked = !composer && !config && /(?:\.(?:conf|cfg|ini|ya?ml|toml|properties|json)|^nginx\.conf)$/i.test(name);
  const save = button(composer ? 'sendCommand' : 'save',commit,composer ? 'Send' : 'Save','primary','Ctrl+S');
  const local = button('saveLocal',async () => {
    try { await call('saveText',{ text:value() }); }
    catch (error) { if (error !== 'cancelled') ui.message(t(error)); }
  },'Download','icon');
  const reload = button('reloadFile',() => read(true),'RefreshCw','icon');
  const host = el('div','editorHost');
  const editor = CodeMirror(host,{
    value:'',theme:'hostdesk',lineNumbers:prefs.numbers,lineWrapping:prefs.wrap,tabSize:prefs.tab,
    indentUnit:prefs.tab,indentWithTabs:!prefs.spaces,matchBrackets:true,autoCloseBrackets:prefs.brackets,
    readOnly:true,dragDrop:false,screenReaderLabel:title,maxHighlightLength:5000,
    extraKeys:{
      'Ctrl-S':commit,'Ctrl-F':showFind,'Ctrl-H':showFind,'Ctrl-G':goTo,'Ctrl-/':'toggleComment',
      'F3':() => seek(false),'Shift-F3':() => seek(true),
      Tab:cm => cm.somethingSelected() ? cm.indentSelection('add') :
        cm.execCommand(prefs.spaces ? 'insertSoftTab' : 'insertTab'),
      'Shift-Tab':cm => cm.indentSelection('subtract'),
      'Ctrl-M':() => mode.focus(),
      Esc:() => { if (!find.hidden) { find.hidden = true; editor.refresh(); } else ui.dismiss(); }
    }
  });
  let snapshot,baseline,dirty = false,working = false;
  function value() { return editor.getValue(eol.value === 'CRLF' ? '\r\n' : '\n'); }
  function changed(next) {
    if (dirty === next) return;
    dirty = next;
    if (dirty && ui.dialog.querySelector('.workFeedback.accent')) ui.message();
    call('dirty',{ value:dirty }).catch(() => {});
  }
  function update() {
    const pos = editor.getCursor();
    status.textContent = [dirty ? '● '+t('unsaved') : '',snapshot?.bom ? 'UTF-8 BOM' : 'UTF-8',
      snapshot?.mode, (pos.line+1)+':'+(pos.ch+1),editor.lineCount()+' '+t('lines')].filter(Boolean).join('   ·   ');
    status.classList.toggle('warning',dirty);
    save.disabled = working || !snapshot || !(dirty || create || composer);
    local.disabled = working || !snapshot;
  }
  function check() {
    if (snapshot && !working) changed(!editor.isClean(baseline) || eol.value !== snapshot.eol);
    update();
  }
  function apply() {
    editor.setOption('mode',mode.value);
    editor.setOption('lineWrapping',prefs.wrap);
    editor.setOption('lineNumbers',prefs.numbers);
    editor.setOption('indentUnit',prefs.tab);
    editor.setOption('tabSize',prefs.tab);
    editor.setOption('indentWithTabs',!prefs.spaces);
    editor.setOption('autoCloseBrackets',prefs.brackets);
    editor.getWrapperElement().style.fontSize = prefs.size+'px';
    editor.refresh();
    try { localStorage.setItem('editorPrefs',JSON.stringify(prefs)); } catch { }
  }
  function busy(value) {
    working = value;
    ui.toolbar.inert = tools.inert = find.inert = working;
    editor.setOption('readOnly',working || !snapshot);
    update();
  }
  const discard = () => !dirty || confirmAction('discard',title,'discardChanges');
  ui.guard = discard;
  ui.signal.addEventListener('abort',() => { changed(false); editor.getWrapperElement().remove(); });
  async function read(force) {
    if (working || (force && !await discard())) return;
    busy(true);
    ui.message(t('busy'),'hint');
    try {
      const file = await load(ui.signal);
      if (ui.signal.aborted) return;
      snapshot = { ...file,eol:file.text.includes('\r\n') ? 'CRLF' : 'LF' };
      eol.value = snapshot.eol;
      mode.value = detect(name,file.text);
      editor.setValue(file.text);
      editor.clearHistory();
      baseline = editor.changeGeneration(true);
      changed(false);
      apply();
      ui.message();
      if (/\r(?!\n)/.test(file.text) || snapshot.eol === 'CRLF' && /(^|[^\r])\n/.test(file.text))
        ui.message(t('mixedLines'),'warning');
    } catch (error) {
      ui.message(t(error),'error',button('retry',() => read(force),'RefreshCw'));
    } finally { busy(false); editor.focus(); }
  }
  async function commit() {
    if (save.disabled || working) return;
    const content = value();
    if (composer && !content.trim()) return;
    if (config || composer) {
      if (!await confirmAction(composer ? 'sendCommand' : 'applyConfig',
        title+'\n\n'+(composer ? content : t('configReview')),composer ? 'execute' : 'save')) return;
    }
    ui.saving = true;
    busy(true);
    ui.message(t('busy'),'hint');
    try {
      if (!config) await approveProduction(tab);
      const result = await write(content,snapshot,backup.checked);
      if (composer) { changed(false); ui.dialog.close(); return; }
      snapshot = { ...result,eol:eol.value };
      baseline = editor.changeGeneration(true);
      changed(false);
      create = false;
      reload.hidden = false;
      ui.message(t('saved'),'accent');
    } catch (error) {
      ui.message(t(error)+(error === 'invalid' ? '' : ' '+t('verifyResult')),'error');
    } finally { ui.saving = false; busy(false); editor.focus(); }
  }
  function showFind() {
    find.hidden = false;
    if (editor.somethingSelected() && editor.getSelection().length < 512) query.value = editor.getSelection();
    query.focus();
    query.select();
    editor.refresh();
  }
  function seek(backward) {
    if (!query.value) return showFind();
    const cursor = pos => editor.getSearchCursor(query.value,pos,!exact.checked);
    let match = cursor(editor.getCursor(backward ? 'from' : 'to'));
    if (!match.find(backward)) {
      match = cursor(backward ? { line:editor.lastLine(),ch:Infinity } : { line:0,ch:0 });
      if (!match.find(backward)) { count.textContent = t('nothing'); return; }
    }
    count.textContent = '';
    editor.setSelection(match.from(),match.to());
    editor.scrollIntoView(match.from(),70);
  }
  function replace(all) {
    if (!query.value || !snapshot || working) return;
    if (!all) {
      if (editor.getSelection() === query.value || !exact.checked && editor.getSelection().toLowerCase() === query.value.toLowerCase())
        editor.replaceSelection(replacement.value);
      return seek(false);
    }
    const cursor = editor.getSearchCursor(query.value,{ line:0,ch:0 },!exact.checked);
    const matches = [];
    while (cursor.findNext()) {
      if (matches.length >= 10000 || matches.length * replacement.value.length > 1048576) {
        count.textContent = t('manyResources'); return;
      }
      matches.push([cursor.from(),cursor.to()]);
    }
    editor.operation(() => {
      for (const [from,to] of matches.reverse()) editor.replaceRange(replacement.value,from,to);
    });
    count.textContent = String(matches.length);
  }
  async function goTo() {
    const line = input('line',editor.getCursor().line+1,'number');
    line.min = 1;
    line.max = editor.lineCount();
    line.required = true;
    if (await modal('line',[line],[['cancel',''],['goLine','yes','primary']],line,() => line.reportValidity())) {
      editor.setCursor(Number(line.value)-1,0); editor.focus();
    }
  }
  mode.onchange = apply;
  eol.onchange = check;
  editor.on('changes',check);
  editor.on('cursorActivity',update);
  query.onkeydown = e => { if (e.key === 'Enter') { e.preventDefault(); seek(e.shiftKey); } };
  find.append(query,replacement,el('label','row',exact,t('case')),count,
    button('previousMatch',() => seek(true),'ChevronUp','icon'),button('next',() => seek(false),'ChevronDown','icon'),
    button('replaceText',() => replace(false)),button('replaceAll',() => replace(true)),
    button('close',() => { find.hidden = true; editor.focus(); editor.refresh(); },'X','icon'));
  for (const [key,values] of [['size',[11,12,13,14,15,16,18,20,24]],['tab',[2,4,8]]]) {
    const field = choice(key === 'size' ? 'fontSize' : 'indent',values.map(n => [n,String(n)]),prefs[key]);
    field.onchange = () => { prefs[key] = Number(field.value); apply(); };
    tools.append(el('label','row',field.title,field));
  }
  for (const key of ['wrap','numbers','spaces','brackets']) {
    const field = input(key,'','checkbox');
    field.checked = prefs[key];
    field.onchange = () => { prefs[key] = field.checked; apply(); };
    tools.append(el('label','row',field,t(key)));
  }
  ui.toolbar.append(mode,button('undo',() => editor.undo(),'Undo2','icon','Ctrl+Z'),
    button('redo',() => editor.redo(),'Redo2','icon','Ctrl+Y'),button('findText',showFind,'Search','icon','Ctrl+F'),
    button('line',goTo,'Hash','icon','Ctrl+G'),button('editorSettings',() => {
      tools.hidden = !tools.hidden; editor.refresh();
    },'Settings2','icon'),reload,el('span','grow'),local,save);
  reload.hidden = create || composer;
  box.append(tools,find,host);
  ui.content.append(box);
  if (!composer) {
    ui.toolbar.append(button('formatData',() => {
      try {
        const source = value();
        let formatted;
        if (mode.value === 'application/json') formatted = JSON.stringify(JSON.parse(source),null,2);
        else if (mode.value === 'yaml') {
          const docs = jsyaml.loadAll(source,null,{schema:jsyaml.JSON_SCHEMA,maxDepth:64});
          formatted = docs.map(doc => jsyaml.dump(doc,{schema:jsyaml.JSON_SCHEMA})).join('---\n');
        } else if (mode.value === 'xml' && !/<!DOCTYPE/i.test(source)) {
          const xml = new DOMParser().parseFromString(source,'application/xml');
          if (xml.querySelector('parsererror')) throw Error();
          function indent(node,level) {
            if (level > 128 || !node.children.length || node.getAttribute('xml:space') === 'preserve') return;
            if ([...node.childNodes].some(ch => ch.nodeType === 4 || (ch.nodeType === 3 && ch.data.trim()))) return;
            for (const ch of [...node.childNodes]) {
              if (ch.nodeType === 3) { ch.remove(); continue; }
              node.insertBefore(xml.createTextNode('\n'+'  '.repeat(level+1)),ch);
              if (ch.nodeType === 1) indent(ch,level+1);
            }
            node.append(xml.createTextNode('\n'+'  '.repeat(level)));
          }
          indent(xml.documentElement,0);
          formatted = (source.match(/^\s*<\?xml[^?]*\?>\s*/)?.[0] || '')+new XMLSerializer().serializeToString(xml);
        } else return ui.message(t('syntaxFormats'),'hint');
        if (formatted.length > 524288) throw Error();
        editor.replaceRange(formatted,{line:0,ch:0},{line:editor.lineCount(),ch:0});
      } catch { ui.message(t('invalid')); }
    },'AlignLeft','icon'));
    ui.toolbar.append(button('compareEdits',() => {
      if (!snapshot) return;
      const view = sheet(tab,'compareEdits','GitCompare',title);
      const before = snapshot.text.split('\n'),after = value().split('\n');
      let start = 0,tail = 0;
      while (start < Math.min(before.length,after.length) && before[start] === after[start]) start++;
      while (tail < Math.min(before.length,after.length)-start && before.at(-1-tail) === after.at(-1-tail)) tail++;
      const body = el('div','resourceBody');
      view.content.append(body);
      for (const [label,lines,style] of [['−',before,'error'],['+',after,'accent']]) {
        const range = lines.slice(start,lines.length-tail);
        body.append(el('h3',style,label+' '+range.length+' · '+t('lines')+' · '+(label === '−' ? snapshot.eol : eol.value)),
          el('pre','',range.map((line,i) => (start+i+1)+'  '+line.replace(/\r$/,'')).join('\n')));
      }
    },'GitCompare','icon'));
    ui.toolbar.append(button('validateSyntax',() => {
      if (!snapshot) return;
      try {
        const text = value();
        if (mode.value === 'application/json') JSON.parse(text);
        else if (mode.value === 'yaml') jsyaml.loadAll(text,() => {},{ schema:jsyaml.JSON_SCHEMA,maxDepth:64 });
        else if (mode.value === 'xml' && !/<!DOCTYPE/i.test(text)) {
          if (new DOMParser().parseFromString(text,'application/xml').querySelector('parsererror')) throw Error();
        } else return ui.message(t('syntaxFormats'),'hint');
        ui.message(t('syntaxOK'),'accent');
      } catch (e) { ui.message(t('invalid')+(e.mark ? ' · '+(e.mark.line+1)+':'+(e.mark.column+1) : '')); }
    },'ListChecks','icon'));
  }
  if (!config && !composer) ui.bottom.append(el('label','row',backup,t('backupBeforeSave')));
  ui.bottom.append(status,eol);
  const observer = new ResizeObserver(() => editor.refresh());
  observer.observe(host);
  ui.signal.addEventListener('abort',() => observer.disconnect());
  await read(false);
}

export function editRemote(tab,name,refresh,create = false) {
  const args = { id:tab.id,name,folder:tab.path,profileId:tab.profile.id };
  return documentEditor(tab,{ name,title:tab.path.replace(/\/$/,'')+'/'+name,create,
    load:async signal => {
      if (create) return { text:'',revision:'',bom:false };
      return readFile(args,false,signal);
    },
    write:async (text,file,backup) => {
      const result = await call('writeDocument',{ ...args,text,backup,bom:file.bom,revision:file.revision });
      create = false;
      refresh();
      return result;
    }
  });
}

async function readFile(args,tail,signal) {
  const stop = () => call('cancel',{ id:args.id }).catch(() => {});
  signal.addEventListener('abort',stop,{ once:true });
  try { return await call('readDocument',{ ...args,tail }); }
  finally { signal.removeEventListener('abort',stop); }
}

export function tailFile(tab,name) {
  const args = { id:tab.id,name,folder:tab.path };
  logs(tab,name,{ read:signal => readFile(args,true,signal) });
}

export function compose(tab,initial,onSent) {
  const title = target(tab);
  documentEditor(tab,{ name:tab.profile.powerShell ? 'command.ps1' : 'command.sh',title,composer:true,
    load:() => ({ text:initial ?? tab.term.getSelection() }),
    write:async text => {
      if (tab.status !== 'connected') throw 'disconnected';
      if (/[\x00-\x09\x0b\x0c\x0e-\x1f\x7f-\x9f]/.test(text)) throw 'invalid';
      await call('input',{ id:tab.id,text:text.replace(/\r?\n/g,'\r').replace(/\r+$/,'')+'\r' });
      await onSent?.();
    }
  });
}

export function library(tab) {
  const ui = sheet(tab,'library','BookOpen');
  const filter = input('filterResources');
  filter.className = 'grow';
  const list = el('div','serviceList');
  const examples = [
    ['CPU · RAM','uptime && free -h'],
    ['Disk · inodes','df -hT && df -i'],
    ['Network','ip -br address && ip route'],
    ['SSH','sshd -t'],
    ['systemd','systemctl --failed --no-pager'],
    ['systemd · errors','journalctl -p err -b --no-pager -n 100'],
    ['Cron','crontab -l'],
    ['TLS','openssl version -a'],
    ['Nginx','nginx -t'],
    ['Docker Compose','docker compose config --quiet && docker compose ps'],
    ['Docker · disk','docker system df -v'],
    ['Kubernetes','kubectl get events --sort-by=.lastTimestamp'],
    ['PostgreSQL','psql -h 127.0.0.1 -U postgres -W'],
    ['MySQL','mysql --host=127.0.0.1 --user=root --password'],
    ['Redis','redis-cli -h 127.0.0.1 --askpass']
  ];
  function draw() {
    list.replaceChildren();
    for (const [title,command] of examples) {
      if (!(title+' '+command).toLowerCase().includes(filter.value.toLowerCase())) continue;
      const preview = button('compose',() => compose(tab,command),'CodeXml');
      list.append(el('div','serviceRow',el('div','grow',el('strong','',title),el('small','mono',command)),preview));
    }
    if (!list.childElementCount) list.append(el('p','hint',t('nothing')));
  }
  filter.oninput = draw;
  ui.toolbar.append(filter);
  ui.content.append(list);
  ui.bottom.append(el('small','hint',t('reviewShell')));
  draw();
}
