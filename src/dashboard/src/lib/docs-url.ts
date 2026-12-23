import { getLocale } from '#lib/paraglide/runtime.js';

/** The docs site (docfx, built from docs/ by scripts/build-docs-site.py). */
export const DOCS_SITE_URL = 'https://aminparsa18.github.io/Flare.Net/';

/** Dashboard locales that have their own docs-site language folder; the rest read the English site. */
const DOCS_LANG_FOLDERS: Record<string, string> = { ru: 'ru/', 'zh-CN': 'zh-CN/' };

/**
 * A docs-site page in the dashboard's current language. `page` is the path under docs/ without
 * the extension (`how-to/instrument/send-browser-telemetry`); omit it for the site's home page.
 */
export function docsUrl(page = ''): string {
	return DOCS_SITE_URL + (DOCS_LANG_FOLDERS[getLocale()] ?? '') + (page ? `${page}.html` : '');
}
