import {el,t,preference,remember} from './ui.js';
import {choice} from './workbench.js';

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
export function appearance(tab) {
  return tab.appearance || preference('display',{})[tab.profile.id] || {};
}
export function styleFields(tab) {
  const current = appearance(tab);
  const glyph = choice('tabIcon',[['',t('automatic')],...Object.entries(symbols).map(([key,value]) => [value,key]),['Terminal','SSH']],current.icon);
  const color = choice('tabColor',[['',t('automatic')],['accent','🟢'],['warning','🟡'],['error','🔴'],['code','🔵']],current.color);
  return {
    fields:[el('label','',t('tabIcon'),glyph),el('label','',t('tabColor'),color)],
    async save() {
      tab.appearance = {icon:glyph.value,color:color.value};
      if (tab.profile.id) await remember('display',{...preference('display',{}),[tab.profile.id]:tab.appearance});
    }
  };
}
export async function compactMode() {
  const compact = document.body.classList.toggle('compactMode');
  await remember('display',{...preference('display',{}),compact});
  window.dispatchEvent(new Event('resize'));
}
