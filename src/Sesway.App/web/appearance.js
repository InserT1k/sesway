import {el,t,icon,modal,preference,remember} from './ui.js';

const symbols = {Ubuntu:'CircleDot',Debian:'Orbit',Windows:'PanelsTopLeft',MikroTik:'Router',Proxmox:'ServerCog',Docker:'Boxes',Kubernetes:'ShipWheel'};
export function platform(p) {
  const source = [p.name,p.group,p.tags,p.wsl?.distribution].join(' ').toLowerCase();
  const name = Object.keys(symbols).find(key => source.includes(key.toLowerCase()));
  return symbols[name] || (p.rdp || p.powerShell ? symbols.Windows : '');
}
export function environmentBadge(p) {
  const match = /(?:^|[,\s/._-])(production|prod|live|прод|stage|staging|dev|development)(?=$|[,\s/._-])/i.exec([p.environment,p.tags].join(' '));
  if (!match) return null;
  const env = match[1].toLowerCase();
  if (env.startsWith('dev')) return el('small','accent','DEV');
  if (env.startsWith('sta')) return el('small','warning','STAGE');
  return el('small','error','PROD');
}
// Icons a profile can wear. Grouped loosely: systems, infrastructure, places, everything else.
export const glyphs = ['Terminal','SquareTerminal','Monitor','Laptop','Server','ServerCog','Database','HardDrive',
  'Cloud','CloudCog','Globe','Network','Router','Wifi','Satellite','Shield','ShieldCheck','LockKeyhole','KeyRound',
  'Cpu','Container','Boxes','Package','ShipWheel','Layers','Archive','Webhook','Workflow','GitBranch','Code',
  'FlaskConical','Bug','Wrench','Gauge','Activity','Flame','Zap','Rocket','Mail','Camera','Printer','Tv','House',
  'Building2','Factory','Store','Warehouse','Briefcase','Gamepad2','Star','Heart','CircleDot','Orbit','PanelsTopLeft'];
export const colors = ['accent','code','warning','error'];
const known = name => glyphs.includes(name) || Object.values(symbols).includes(name);

// The icon a profile shows when nobody picked one.
export function defaultGlyph(p) {
  return platform(p) || (p.wsl ? 'PanelTopDashed' : p.rdp ? 'Monitor' : p.vnc ? 'ScreenShare' : p.powerShell ? 'SquareTerminal' : 'Terminal');
}
// Icon and colour are kept per profile on this computer, so shared profiles can have them too.
export function profileStyle(p) {
  const saved = p?.id ? preference('display',{})[p.id] : null;
  return saved && typeof saved === 'object' ? saved : {};
}
export function glyph(p,style = profileStyle(p)) {
  return known(style.icon) ? style.icon : defaultGlyph(p);
}
export function tint(style) {
  return colors.includes(style.color) ? 'var(--'+style.color+')' : '';
}
export function appearance(tab) {
  return tab.appearance || profileStyle(tab.profile);
}

// A grid of icons and a row of colour dots. Both are radio groups, so arrows move between them.
export function stylePicker(p,current = profileStyle(p)) {
  const name = 'look'+Math.random().toString(36).slice(2);
  const option = (group,value,label,content,checked) => {
    const radio = el('input');
    radio.type = 'radio';
    radio.name = name+group;
    radio.value = value;
    radio.checked = checked;
    radio.setAttribute('aria-label',label);
    const cell = el('label','',radio,content);
    cell.title = label;
    return cell;
  };
  const auto = defaultGlyph(p);
  const icons = el('div','glyphGrid',
    option('i','',t('automatic'),icon(auto),!known(current.icon)),
    ...glyphs.filter(g => g !== auto).map(g => option('i',g,g,icon(g),current.icon === g)));
  icons.firstChild.classList.add('auto');
  icons.setAttribute('role','radiogroup');
  icons.setAttribute('aria-label',t('tabIcon'));
  const swatches = el('div','swatches',
    option('c','',t('automatic'),el('span','swatch'),!colors.includes(current.color)),
    ...colors.map(c => {
      const dot = el('span','swatch');
      dot.style.background = 'var(--'+c+')';
      return option('c',c,t('color.'+c),dot,current.color === c);
    }));
  swatches.setAttribute('role','radiogroup');
  swatches.setAttribute('aria-label',t('tabColor'));
  const preview = el('span','glyphPreview');
  const caption = el('div','grow',el('strong','cut',p.name || ''),el('small','hint',t('iconHint')));
  const node = el('div','stylePicker',el('div','pickerHead',preview,caption),icons,swatches);
  const value = () => ({
    icon:node.querySelector('.glyphGrid input:checked')?.value || '',
    color:node.querySelector('.swatches input:checked')?.value || ''
  });
  const show = () => {
    const v = value();
    preview.replaceChildren(icon(v.icon || auto));
    preview.style.color = tint(v);
  };
  node.addEventListener('change',show);
  show();
  return { node,value };
}

export async function saveStyle(p,style) {
  if (!p?.id) return;
  const display = {...preference('display',{})};
  if (style.icon || style.color) display[p.id] = {icon:style.icon,color:style.color};
  else delete display[p.id];
  await remember('display',display);
  window.dispatchEvent(new CustomEvent('profileStyle',{detail:{id:p.id,style}}));
}

export async function chooseStyle(p) {
  const picker = stylePicker(p);
  if (await modal('profileIcon',[picker.node],[['cancel',''],['save','ok','primary']],
    picker.node.querySelector('input:checked')) === 'ok') await saveStyle(p,picker.value());
}
export async function compactMode() {
  const compact = document.body.classList.toggle('compactMode');
  await remember('display',{...preference('display',{}),compact});
  window.dispatchEvent(new Event('resize'));
}
