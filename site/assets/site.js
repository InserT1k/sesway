// Remembers the language picked on the site, switches the screenshots and marks the header once the page scrolls.
for (const link of document.querySelectorAll('[data-lang]'))
  link.addEventListener('click', () => { try { localStorage.setItem('sesway-lang', link.dataset.lang); } catch {} });

const tabs = [...document.querySelectorAll('[role=tab]')];
function select(tab, focus) {
  for (const t of tabs) {
    const on = t === tab;
    t.setAttribute('aria-selected', on);
    t.tabIndex = on ? 0 : -1;
    document.getElementById(t.getAttribute('aria-controls')).hidden = !on;
  }
  if (focus) tab.focus();
}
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

const header = document.querySelector('.top');
addEventListener('scroll', () => header.classList.toggle('scrolled', scrollY > 8), { passive: true });

// The packets that run along the hero routes stop for people who asked for less motion.
const route = document.querySelector('.route svg');
const still = matchMedia('(prefers-reduced-motion: reduce)');
const motion = () => still.matches ? route?.pauseAnimations() : route?.unpauseAnimations();
motion(); still.addEventListener('change', motion);
