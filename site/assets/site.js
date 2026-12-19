// Remembers the language picked on the site, runs the tab lists, points the download button at the visitor's system
// and marks the header once the page scrolls.
for (const link of document.querySelectorAll('[data-lang]'))
  link.addEventListener('click', () => { try { localStorage.setItem('sesway-lang', link.dataset.lang); } catch {} });

function select(tab, focus) {
  for (const t of tab.parentElement.querySelectorAll('[role=tab]')) {
    const on = t === tab;
    t.setAttribute('aria-selected', on);
    t.tabIndex = on ? 0 : -1;
    document.getElementById(t.getAttribute('aria-controls')).hidden = !on;
  }
  if (focus) tab.focus();
}
for (const list of document.querySelectorAll('[role=tablist]')) {
  const tabs = [...list.querySelectorAll('[role=tab]')];
  tabs.forEach((tab, i) => {
    tab.addEventListener('click', () => select(tab));
    tab.addEventListener('keydown', e => {
      const step = { ArrowRight: 1, ArrowLeft: -1 }[e.key];
      if (e.key === 'Home') select(tabs[0], true);
      else if (e.key === 'End') select(tabs.at(-1), true);
      else if (step) select(tabs[(i + step + tabs.length) % tabs.length], true);
      else return;
      e.preventDefault();
    });
  });
}

// Windows gets the Releases page straight away; Linux and macOS go to their part of the download section.
const platform = (navigator.userAgentData?.platform || navigator.platform || navigator.userAgent).toLowerCase();
const os = /mac|iphone|ipad/.test(platform) ? 'macos' : /linux|x11|cros/.test(platform) && !/android/.test(navigator.userAgent.toLowerCase()) ? 'linux' : null;
const get = document.getElementById('get');
if (os && get) {
  get.textContent = get.dataset[os];
  get.href = '#download';
  get.addEventListener('click', () => select(document.getElementById('tab-' + os)));
  const tab = document.getElementById('tab-' + os);
  if (tab) select(tab);
}

for (const button of document.querySelectorAll('.copy'))
  button.addEventListener('click', async () => {
    const text = button.closest('figure').querySelector('code').textContent;
    try { await navigator.clipboard.writeText(text); } catch { return; }
    const label = button.textContent;
    button.textContent = button.dataset.copied;
    setTimeout(() => { button.textContent = label; }, 1600);
  });

const header = document.querySelector('.top');
addEventListener('scroll', () => header.classList.toggle('scrolled', scrollY > 8), { passive: true });

// The packets that run along the hero routes stop for people who asked for less motion.
const route = document.querySelector('.route svg');
const still = matchMedia('(prefers-reduced-motion: reduce)');
const motion = () => still.matches ? route?.pauseAnimations() : route?.unpauseAnimations();
motion(); still.addEventListener('change', motion);
