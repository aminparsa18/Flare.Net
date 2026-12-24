// The Logs panel's country map (ADR-0294): log counts per two-letter country code, read from
// the attribute the GeoIP pipeline action writes (ADR-0293), drawn over the bundled outlines
// in ./country-outlines.json. This module is the pure part - classifying the values the
// server returns and turning counts into color classes - so it can be tested without a
// browser. The outlines themselves are loaded on demand by CountryMapVisualization.svelte.

/** How a Logs panel is drawn. `volume` is the stacked volume chart every Logs panel had before. */
export type LogsPanelVisualization = 'volume' | 'countryMap';

export const LOGS_PANEL_VISUALIZATIONS: readonly LogsPanelVisualization[] = ['volume', 'countryMap'];

/** Lenient read of a stored `visualization` on a Logs panel - anything else (including a
 *  Metrics visualization name) is the volume chart, so existing panels look the same. */
export function parseLogsVisualization(raw: unknown): LogsPanelVisualization {
	return raw === 'countryMap' ? 'countryMap' : 'volume';
}

/** The attribute the GeoIP pipeline action writes when its rule has no key prefix. */
export const DEFAULT_COUNTRY_KEY = 'geo.country.iso_code';

/** A panel's stored `countryKey`, or the default when it's missing or blank. */
export function parseCountryKey(raw: unknown): string {
	return typeof raw === 'string' && raw.trim() ? raw.trim() : DEFAULT_COUNTRY_KEY;
}

/**
 * Most distinct values one query asks for. ISO 3166-1 has 249 codes, plus `XK` for Kosovo
 * and the empty "no country" value; the rest is headroom for unexpected values. Hitting it
 * is reported (`CountrySummary.truncated`) rather than silently dropping the remainder.
 */
export const COUNTRY_VALUES_LIMIT = 300;

/** `mapped`: drawn on the map. `unmapped`: a real region with no outline (too small, or
 *  Antarctica). `unknown`: not a region code at all. `missing`: logs without the attribute. */
export type CountryRowKind = 'mapped' | 'unmapped' | 'unknown' | 'missing';

export interface CountryRow {
	/** The attribute value exactly as stored - `''` for `missing`. What a click filters on. */
	value: string;
	count: number;
	kind: CountryRowKind;
}

export interface CountrySummary {
	/** Every value, most logs first. */
	rows: CountryRow[];
	/** Count per drawn country code. */
	byCode: Map<string, number>;
	total: number;
	/** Logs without the attribute (or with it empty). */
	missing: number;
	/** Logs whose value isn't a region code. */
	unknown: number;
	/** Logs in a real region that has no outline on the map. */
	unmapped: number;
	/** Largest count of any drawn country - the top of the color scale. */
	peak: number;
	/** The server returned `COUNTRY_VALUES_LIMIT` values, so some may be missing. */
	truncated: boolean;
}

/** True for a two-letter code `Intl` knows as a region (`US`, `XK`), false for anything else (`us`, `ZZ`, `USA`). */
export function isRegionCode(value: string): boolean {
	return regionName(value, 'en') !== null;
}

/** The localized region name for a two-letter code, or `null` if it isn't one. */
export function regionName(code: string, locale: string): string | null {
	// ZZ is CLDR's "Unknown Region", which Intl names rather than rejecting.
	if (!/^[A-Z]{2}$/.test(code) || code === 'ZZ') return null;
	try {
		return new Intl.DisplayNames([locale], { type: 'region', fallback: 'none' }).of(code) ?? null;
	} catch {
		return null;
	}
}

export function summarizeCountries(values: readonly { value: string; count: number }[], drawn: ReadonlySet<string>, limit = COUNTRY_VALUES_LIMIT): CountrySummary {
	const rows: CountryRow[] = [];
	const byCode = new Map<string, number>();
	let total = 0;
	let missing = 0;
	let unknown = 0;
	let unmapped = 0;
	let peak = 0;
	for (const { value, count } of values) {
		if (count <= 0) continue;
		total += count;
		let kind: CountryRowKind;
		if (value.trim() === '') {
			kind = 'missing';
			missing += count;
		} else if (drawn.has(value)) {
			kind = 'mapped';
			byCode.set(value, (byCode.get(value) ?? 0) + count);
			peak = Math.max(peak, byCode.get(value)!);
		} else if (isRegionCode(value)) {
			kind = 'unmapped';
			unmapped += count;
		} else {
			kind = 'unknown';
			unknown += count;
		}
		rows.push({ value, count, kind });
	}
	rows.sort((a, b) => b.count - a.count || a.value.localeCompare(b.value));
	return { rows, byCode, total, missing, unknown, unmapped, peak, truncated: values.length >= limit };
}

/** How many color classes the map uses at most - one per `--map-N` token. */
export const MAP_CLASS_COUNT = 5;

/** Rounds up to two significant digits, so legend bounds read as 150 or 2,400 rather than 147 or 2,371. */
function niceCeil(n: number): number {
	if (n < 100) return Math.ceil(n);
	const magnitude = 10 ** (Math.floor(Math.log10(n)) - 1);
	return Math.ceil(n / magnitude) * magnitude;
}

/**
 * Inclusive upper bounds of each color class for counts from 1 to `peak`. Counts per country
 * are heavy-tailed (one country often has most of the traffic), so the classes are spaced
 * on a log scale; with a linear one every country but the largest would share the lightest
 * color. Small peaks get one class per value. The last bound is always `peak`.
 */
export function classBreaks(peak: number): number[] {
	if (peak <= 0) return [];
	if (peak <= MAP_CLASS_COUNT) return Array.from({ length: peak }, (_, i) => i + 1);
	const breaks: number[] = [];
	for (let i = 1; i < MAP_CLASS_COUNT; i++) {
		const bound = Math.min(peak - 1, niceCeil(Math.expm1((Math.log1p(peak) * i) / MAP_CLASS_COUNT)));
		if (bound > (breaks.at(-1) ?? 0)) breaks.push(bound);
	}
	breaks.push(peak);
	return breaks;
}

/** The class `count` falls in, or -1 for none (zero, or above the last bound). */
export function classIndex(count: number, breaks: readonly number[]): number {
	if (count <= 0) return -1;
	return breaks.findIndex((bound) => count <= bound);
}

/** The `--map-N` token (1-based) a class uses. With fewer classes than tokens, the darkest
 *  ones are used, so a single busy country still reads as "most" rather than "least". */
export function classColorVar(index: number, classCount: number): string {
	return `--map-${MAP_CLASS_COUNT - classCount + index + 1}`;
}

/** Each class's `[from, to]` count range, for the legend. */
export function classRanges(breaks: readonly number[]): { from: number; to: number }[] {
	return breaks.map((to, i) => ({ from: i === 0 ? 1 : breaks[i - 1] + 1, to }));
}
