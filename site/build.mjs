// Builds sesway.com into _site/: node site/build.mjs
import { cpSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { en, uk, links } from './content.mjs';

const here = dirname(fileURLToPath(import.meta.url));
const out = join(here, '..', '_site');
const origin = 'https://sesway.com';
const version = JSON.parse(readFileSync(join(here, '..', 'package.json'), 'utf8')).version;
const esc = s => String(s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
const mark = readFileSync(join(here, 'assets', 'sesway-mark.svg'), 'utf8').replace('<svg ', '<svg aria-hidden="true" focusable="false" ').replace(/id="bg"/, 'id="markbg"').replace('url(#bg)', 'url(#markbg)');
const markInner = mark.slice(mark.indexOf('>') + 1, mark.lastIndexOf('</svg>')).replace('id="markbg"', 'id="routebg"').replace('url(#markbg)', 'url(#routebg)');
const ext = (href, text, cls = '') => `<a href="${href}"${cls ? ` class="${cls}"` : ''}>${esc(text)}</a>`;

function route(t) {
  const ends = [
    { y: 60, name: 'web-01', kind: 'SSH', d: 'M250 104 C 312 104, 318 60, 380 60' },
    { y: 140, name: 'db-01', kind: 'SSH', d: 'M250 104 C 312 104, 318 140, 380 140' },
    { y: 262, name: 'app-01', kind: 'RDP', d: 'M76 210 C 214 210, 236 262, 380 262' },
    { y: 342, name: 'local', kind: t.hero.route.local, d: 'M76 210 C 214 210, 236 342, 380 342' },
  ];
  return `<figure class="route" aria-label="${esc(t.hero.route.tabs)}">
<svg viewBox="0 0 540 400" role="img" aria-hidden="true">
<path class="wire" pathLength="1" d="M76 210 C 160 210, 166 104, 250 104"/>
${ends.map((e, i) => `<path class="wire w${i + 1}" pathLength="1" d="${e.d}"/>`).join('\n')}
<g class="hop"><circle cx="250" cy="104" r="17"/><circle class="core" cx="250" cy="104" r="6"/><text x="250" y="148" text-anchor="middle">${esc(t.hero.route.bastion)}</text></g>
${ends.map((e, i) => `<g class="end e${i + 1}"><rect x="380" y="${e.y - 21}" width="150" height="42" rx="12"/><text class="name" x="398" y="${e.y + 5}">${e.name}</text><text class="kind" x="512" y="${e.y + 5}" text-anchor="end">${e.kind}</text></g>`).join('\n')}
${[['M76 210 C 160 210, 166 104, 250 104 C 312 104, 318 60, 380 60', 0], ['M76 210 C 214 210, 236 262, 380 262', 1.1], ['M76 210 C 160 210, 166 104, 250 104 C 312 104, 318 140, 380 140', 2.3], ['M76 210 C 214 210, 236 342, 380 342', 3.4]].map(([d, at]) => `<circle class="packet" r="4.5" style="animation-delay:${(2 + at).toFixed(1)}s"><animateMotion dur="1.6s" begin="${(2 + at).toFixed(1)}s;p${at * 10}.end+3.2s" id="p${at * 10}" path="${d}" fill="freeze" calcMode="spline" keyTimes="0;1" keySplines=".45 0 .25 1"/></circle>`).join('\n')}
<g class="pc"><svg x="22" y="156" width="108" height="108" viewBox="0 0 256 256">${markInner}</svg><text x="76" y="296" text-anchor="middle">${esc(t.hero.route.pc)}</text></g>
</svg>
<figcaption>${esc(t.hero.route.tabs)}</figcaption>
</figure>`;
}

function shot(id, lang, alt, eager) {
  return `<img src="/img/${id}-${lang}-1x.webp" srcset="/img/${id}-${lang}-1x.webp 1280w, /img/${id}-${lang}.webp 2560w" sizes="(min-width: 1180px) 1100px, 94vw" width="1280" height="800" alt="${esc(alt)}" ${eager ? 'fetchpriority="high"' : 'loading="lazy"'} decoding="async">`;
}

function jsonld(t) {
  const url = origin + t.path;
  return JSON.stringify([
    {
      '@context': 'https://schema.org', '@type': 'SoftwareApplication', name: 'Sesway', url,
      description: t.description, applicationCategory: 'DeveloperApplication', applicationSubCategory: 'Remote access',
      operatingSystem: 'Windows 10, Windows 11, Linux, macOS 13', softwareVersion: version, inLanguage: ['en', 'uk'],
      license: 'https://www.gnu.org/licenses/gpl-3.0.html', downloadUrl: links.latest, codeRepository: links.repo,
      image: `${origin}/img/sftp-${t.lang}.webp`, screenshot: `${origin}/img/sftp-${t.lang}.webp`,
      offers: { '@type': 'Offer', price: '0', priceCurrency: 'USD' },
    },
    {
      '@context': 'https://schema.org', '@type': 'FAQPage', inLanguage: t.lang,
      mainEntity: t.faq.items.map(([q, a]) => ({ '@type': 'Question', name: q, acceptedAnswer: { '@type': 'Answer', text: a } })),
    },
  ]).replace(/</g, '\\u003c');
}

function head(t, { title = t.title, description = t.description, index = true } = {}) {
  const url = origin + t.path;
  return `<!doctype html>
<html lang="${t.lang}">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>${esc(title)}</title>
<meta name="description" content="${esc(description)}">
${index ? `<link rel="canonical" href="${url}">
<link rel="alternate" hreflang="en" href="${origin}/">
<link rel="alternate" hreflang="uk" href="${origin}/uk/">
<link rel="alternate" hreflang="x-default" href="${origin}/">` : '<meta name="robots" content="noindex">'}
<meta name="theme-color" content="#f2f6f3" media="(prefers-color-scheme: light)">
<meta name="theme-color" content="#0e1b16" media="(prefers-color-scheme: dark)">
<meta name="color-scheme" content="light dark">
<meta property="og:type" content="website">
<meta property="og:site_name" content="Sesway">
<meta property="og:title" content="${esc(title)}">
<meta property="og:description" content="${esc(description)}">
<meta property="og:url" content="${url}">
<meta property="og:locale" content="${t.lang === 'uk' ? 'uk_UA' : 'en_US'}">
<meta property="og:locale:alternate" content="${t.lang === 'uk' ? 'en_US' : 'uk_UA'}">
<meta property="og:image" content="${origin}/assets/og-${t.lang}.png">
<meta property="og:image:width" content="1200">
<meta property="og:image:height" content="630">
<meta property="og:image:alt" content="${esc(t.ogAlt)}">
<meta name="twitter:card" content="summary_large_image">
<link rel="icon" href="/assets/sesway-mark.svg" type="image/svg+xml">
<link rel="icon" href="/assets/favicon-32.png" sizes="32x32" type="image/png">
<link rel="apple-touch-icon" href="/assets/apple-touch-icon.png">
<link rel="manifest" href="/site.webmanifest">
<link rel="preload" href="/assets/fonts/onest-${t.lang === 'uk' ? 'cyrillic' : 'latin'}-wght-normal.woff2" as="font" type="font/woff2" crossorigin>
<link rel="stylesheet" href="/assets/site.css?v=${version}">
<script>${langScript(t)}</script>
${index ? `<script type="application/ld+json">${jsonld(t)}</script>` : ''}
</head>`;
}

// The English page lives at / and sends visitors whose browser prefers Ukrainian to /uk/,
// unless they picked a language on the site before. Search engines get both pages through hreflang.
function langScript(t) {
  if (t.lang !== 'en') return `document.documentElement.classList.add('js')`;
  return `document.documentElement.classList.add('js');try{var s=localStorage.getItem('sesway-lang'),l=(navigator.languages||[navigator.language||''])[0]||'';if(location.pathname==='/'&&(s==='uk'||(!s&&/^uk\\b/i.test(l))))location.replace('/uk/'+location.hash)}catch(e){}`;
}

function header(t) {
  const n = t.nav;
  return `<a class="skip" href="#main">${esc(t.skip)}</a>
<header class="top">
<a class="brand" href="${t.path}" aria-label="Sesway">${mark}<span>Sesway</span></a>
<nav aria-label="${t.lang === 'uk' ? 'Розділи' : 'Sections'}">
<a href="#features">${esc(n.features)}</a><a href="#security">${esc(n.security)}</a><a href="#download">${esc(n.download)}</a><a href="#faq">${esc(n.faq)}</a>
</nav>
<div class="tools">
<a class="lang" href="${t.other.path}" hreflang="${t.other.lang}" lang="${t.other.lang}" data-lang="${t.other.lang}">${esc(t.other.label)}</a>
<a class="gh" href="${links.repo}" aria-label="GitHub"><svg viewBox="0 0 16 16" aria-hidden="true"><path d="M8 0C3.58 0 0 3.58 0 8c0 3.54 2.29 6.53 5.47 7.59.4.07.55-.17.55-.38 0-.19-.01-.82-.01-1.49-2.01.37-2.53-.49-2.69-.94-.09-.23-.48-.94-.82-1.13-.28-.15-.68-.52-.01-.53.63-.01 1.08.58 1.23.82.72 1.21 1.87.87 2.33.66.07-.52.28-.87.51-1.07-1.78-.2-3.64-.89-3.64-3.95 0-.87.31-1.59.82-2.15-.08-.2-.36-1.02.08-2.12 0 0 .67-.21 2.2.82.64-.18 1.32-.27 2-.27s1.36.09 2 .27c1.53-1.04 2.2-.82 2.2-.82.44 1.1.16 1.92.08 2.12.51.56.82 1.27.82 2.15 0 3.07-1.87 3.75-3.65 3.95.29.25.54.73.54 1.48 0 1.07-.01 1.93-.01 2.2 0 .21.15.46.55.38A8.01 8.01 0 0 0 16 8c0-4.42-3.58-8-8-8"/></svg></a>
</div>
</header>`;
}

function footer(t) {
  return `<footer class="foot">
<div class="wrap">
<p class="brand">${mark}<span>Sesway</span></p>
<p>${esc(t.footer.about)}</p>
<ul>${t.footer.links.map(([text, key]) => `<li>${ext(links[key], text)}</li>`).join('')}<li><a href="${t.other.path}" hreflang="${t.other.lang}" lang="${t.other.lang}" data-lang="${t.other.lang}">${esc(t.other.label)}</a></li></ul>
</div>
</footer>
<script src="/assets/site.js?v=${version}" defer></script>`;
}

function page(t) {
  const h = t.hero, tour = t.tour;
  return `${head(t)}
<body>
${header(t)}
<main id="main">
<section class="hero">
<div class="pitch">
<h1>${esc(h.h1)}</h1>
<p class="lede">${esc(h.lede)}</p>
<p class="cta"><a class="button primary" id="get" href="${links.latest}" data-linux="${esc(h.download.linux)}" data-macos="${esc(h.download.macos)}">${esc(h.download.windows)}</a><a class="button" href="${links.repo}">${esc(h.source)}</a></p>
<ul class="facts">${h.facts.map(f => `<li>${esc(f)}</li>`).join('')}</ul>
</div>
${route(t)}
</section>

<section class="tour" aria-labelledby="tour-h">
<div class="wrap narrow">
<h2 id="tour-h">${esc(tour.h2)}</h2>
<p>${esc(tour.lede)}</p>
</div>
<div class="viewer">
<div class="tabs" role="tablist" aria-labelledby="tour-h">
${tour.tabs.map((s, i) => `<button role="tab" id="tab-${s.id}" aria-controls="panel-${s.id}" aria-selected="${i === 0}" tabindex="${i === 0 ? 0 : -1}">${esc(s.label)}</button>`).join('\n')}
</div>
<div class="screens">
${tour.tabs.map((s, i) => `<figure role="tabpanel" id="panel-${s.id}" aria-labelledby="tab-${s.id}"${i ? ' hidden' : ''}>
<div class="frame">${shot(s.id, t.lang, `${s.label}: ${s.text}`, i === 0)}</div>
<figcaption>${esc(s.text)}</figcaption>
</figure>`).join('\n')}
</div>
</div>
</section>

<section id="features" class="features wrap" aria-labelledby="features-h">
<h2 id="features-h">${esc(t.features.h2)}</h2>
<dl>${t.features.items.map(([k, v]) => `<div><dt>${esc(k)}</dt><dd>${esc(v)}</dd></div>`).join('\n')}</dl>
</section>

<section id="security" class="security" aria-labelledby="security-h">
<div class="wrap split">
<div>
<h2 id="security-h">${esc(t.security.h2)}</h2>
<p class="lede">${esc(t.security.lede)}</p>
<div class="key" aria-hidden="true"><span>${esc(t.security.fingerprintLabel)}</span><code>ssh-ed25519<br>SHA256:C7a76Yx9I29SCWNd/hoXvC8YGVBmtRaAdutaWR8oHw</code></div>
<p>${ext(links.security, t.security.report, 'more')}</p>
</div>
<dl>${t.security.items.map(([k, v]) => `<div><dt>${esc(k)}</dt><dd>${esc(v)}</dd></div>`).join('\n')}</dl>
</div>
</section>

<section id="download" class="download wrap" aria-labelledby="download-h">
<h2 id="download-h">${esc(t.download.h2)}</h2>
<p class="lede">${esc(t.download.lede)}</p>
<div class="tabs left" role="tablist" aria-labelledby="download-h">
${Object.entries(t.download.platforms).map(([id, p], i) => `<button role="tab" id="tab-${id}" aria-controls="panel-${id}" aria-selected="${i === 0}" tabindex="${i === 0 ? 0 : -1}">${esc(p.label)}</button>`).join('\n')}
</div>
${Object.entries(t.download.platforms).map(([id, p], i) => `<div class="platform" role="tabpanel" id="panel-${id}" aria-labelledby="tab-${id}"${i ? ' hidden' : ''}>
<dl class="packages">${p.rows.map(([k, v]) => `<div><dt>${esc(k)}</dt><dd>${esc(v)}</dd></div>`).join('\n')}</dl>
${(p.shells || []).map(([label, code], n, all) => `<figure class="shell"><figcaption>${esc(label)}<button type="button" class="copy" data-copied="${esc(p.copied)}">${esc(p.copy)}</button></figcaption><pre><code>${esc(code)}</code></pre>${n === all.length - 1 ? `<p class="small">${esc(p.fingerprint)}</p>` : ''}</figure>`).join('\n')}
<p class="cta"><a class="button primary" href="${links[p.href]}">${esc(p.button)}</a></p>
<p class="small">${esc(p.req)}</p>
<p class="note">${esc(p.note)}</p>
${p.extra ? `<p class="small">${esc(p.extra)}</p>` : ''}
</div>`).join('\n')}
<p class="small policy">${ext(links.signing, t.download.signing)} ${ext(links.privacy, t.download.privacy)}</p>
</section>

<section id="faq" class="faq wrap" aria-labelledby="faq-h">
<h2 id="faq-h">${esc(t.faq.h2)}</h2>
${t.faq.items.map(([q, a]) => `<details><summary>${esc(q)}</summary><p>${esc(a)}</p></details>`).join('\n')}
</section>
</main>
${footer(t)}
</body>
</html>
`;
}

function notFound(t) {
  return `${head(t, { title: `${t.notFound.title}: Sesway`, index: false })}
<body>
${header(t)}
<main id="main" class="missing wrap">
<h1>${esc(t.notFound.title)}</h1>
<p>${esc(t.notFound.text)}</p>
<p><a class="button primary" href="${t.path}">${esc(t.notFound.back)}</a></p>
</main>
${footer(t)}
</body>
</html>
`;
}

rmSync(out, { recursive: true, force: true });
mkdirSync(join(out, 'uk'), { recursive: true });
for (const dir of ['assets', 'img']) cpSync(join(here, dir), join(out, dir), { recursive: true });
for (const file of ['CNAME', 'robots.txt', 'site.webmanifest', '.nojekyll', 'google6777016a0b66ee87.html', 'BingSiteAuth.xml']) cpSync(join(here, file), join(out, file));
writeFileSync(join(out, 'index.html'), page(en));
writeFileSync(join(out, 'uk', 'index.html'), page(uk));
writeFileSync(join(out, '404.html'), notFound(en));
const today = new Date().toISOString().slice(0, 10);
writeFileSync(join(out, 'sitemap.xml'), `<?xml version="1.0" encoding="UTF-8"?>
<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9" xmlns:xhtml="http://www.w3.org/1999/xhtml">
${['/', '/uk/'].map(p => `<url><loc>${origin}${p}</loc><lastmod>${today}</lastmod>
<xhtml:link rel="alternate" hreflang="en" href="${origin}/"/>
<xhtml:link rel="alternate" hreflang="uk" href="${origin}/uk/"/>
<xhtml:link rel="alternate" hreflang="x-default" href="${origin}/"/></url>`).join('\n')}
</urlset>
`);
console.log('built', out);
