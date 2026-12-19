# sesway.com

The project website. It is plain HTML, CSS and a little JavaScript with no dependencies, built by one Node script and published to GitHub Pages by `.github/workflows/pages.yml` on every push to `main` that touches `site/`.

- `content.mjs` holds all text in English and Ukrainian. Keep both languages in step.
- `build.mjs` writes the pages to `_site/`: English at `/`, Ukrainian at `/uk/`, plus `404.html` and `sitemap.xml`.
- `google*.html` and `BingSiteAuth.xml` prove ownership to Google Search Console and Bing Webmaster Tools. Keep them, or those tools lose access.
- `assets/` has the styles, script, fonts (Onest and Cascadia Mono, both SIL OFL 1.1), icons and the social preview images.
- `img/` has the app screenshots in WebP, at 1280 and 2560 pixels wide.
- Linux and macOS packages are not in a release yet, so their download panels point at GitHub Actions test builds. Once a release has them, change `href` and the notes in `content.mjs`.

## Preview

```
node site/build.mjs
python3 -m http.server -d _site 8080
```

## Language

The English page is at `/`. A visitor whose browser prefers Ukrainian is sent to `/uk/` on their first visit, and the language link in the header or footer remembers their choice in `localStorage`. Search engines see both pages through `hreflang` links and the sitemap.

## Screenshots

`scripts/site-screenshots.mjs` drives the real interface against the SSH fixture, like `tests/ui.mjs`, and saves PNG screenshots in both languages:

```
npm ci && npm run assets
dotnet build tests/UiHost -c Release
node scripts/site-screenshots.mjs artifacts/site-shots
```

On Linux it needs `/usr/lib/openssh/sftp-server` (package `openssh-sftp-server`). Convert each `NAME-LANG.png` to `site/img/NAME-LANG.webp` at full size and `site/img/NAME-LANG-1x.webp` at 1280×800, for example with `cwebp -q 80`.
