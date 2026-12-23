// docfx "modern" template extension for the Flare docs site (built by scripts/build-docs-site.py).
// Each language is its own docfx site: English at the site root, translations in /ru/, /fr/,
// /zh-CN/, with identical page paths. docfx's built-in locale selector (`locales`, docfx 2.82+)
// switches between them and keeps the reader on the same page.

const GITHUB = 'https://github.com/aminparsa18/Flare.Net';
const LANGS = [
  { code: 'en', dir: '', label: 'English', suffix: '' },
  { code: 'ru', dir: 'ru/', label: 'Русский', suffix: '.ru' },
  { code: 'fr', dir: 'fr/', label: 'Français', suffix: '.fr' },
  { code: 'zh-CN', dir: 'zh-CN/', label: '中文', suffix: '.zh-CN' },
];
const EDIT_LABEL = { en: 'Edit this page', ru: 'Редактировать', fr: 'Modifier cette page', 'zh-CN': '编辑此页' };

function context() {
  const current = LANGS.find((l) => l.code === document.documentElement.lang) ?? LANGS[0];
  const rel = document.querySelector('meta[name="docfx:rel"]')?.getAttribute('content') ?? '';
  const langRoot = new URL(rel || './', location.href);
  const siteRoot = new URL(current.dir ? '../' : './', langRoot);
  let page = location.href.slice(langRoot.href.length).split(/[?#]/)[0];
  if (page === '' || page.endsWith('/')) page += 'index.html';
  return { current, siteRoot, page };
}

function addEditLink({ current, page }) {
  const article = document.querySelector('article');
  if (!article || !page.endsWith('.html')) return;
  const stem = page.slice(0, -'.html'.length);
  if (stem === 'index') return; // the home page is generated from docs/site/strings.json, not one page
  // The home page and section landing pages are generated from the docs index (README).
  const generated = stem === 'index' || stem.endsWith('/index');
  const source = generated ? `README${current.suffix}.md` : `${stem}${current.suffix}.md`;
  const a = document.createElement('a');
  a.href = `${GITHUB}/blob/main/docs/${source}`;
  a.className = 'flare-edit d-print-none';
  a.innerHTML = `<i class="bi bi-pencil-square"></i> ${EDIT_LABEL[current.code] ?? EDIT_LABEL.en}`;
  a.style.display = 'inline-block';
  a.style.marginTop = '2rem';
  article.appendChild(a);
}

const ctx = context();

export default {
  iconLinks: [{ icon: 'github', href: GITHUB, title: 'GitHub' }],
  // Absolute URLs from the page's own location, so the selector works both on GitHub Pages
  // (under /Flare.Net/) and in a local `docfx serve` (at /).
  locales: LANGS.map((l) => ({ label: l.label, url: new URL(l.dir, ctx.siteRoot).href })),
  start: () => addEditLink(ctx),
};
