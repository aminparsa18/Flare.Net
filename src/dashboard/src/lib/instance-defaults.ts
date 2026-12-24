// Instance defaults for user preferences (ADR-0291): an Admin's starting theme, layout and time zone
// for users who have saved none of their own. The appearance and regional stores apply them.
//
// Each store keeps the values it last applied (its "base") in localStorage. That is how an untouched
// browser is told apart from a customized one after the Admin changes the defaults: untouched means
// "still equal to the base", so it follows the change instead of uploading the old defaults as its own.
import { browser } from '$app/env';
import { API_BASE_URL, apiFetch } from '#lib/api.ts';

const PATH = '/api/settings/ui-defaults';

/** Values are unvalidated: each store checks the fields it uses, like it does for stored preferences. */
export interface UiDefaults {
	theme?: string | null;
	navLayout?: string | null;
	density?: string | null;
	contentWidth?: string | null;
	timeZone?: string | null;
}

export interface UiDefaultsSetting extends UiDefaults {
	updatedAt?: string | null;
	updatedBy?: string;
}

export type BaseName = 'appearance' | 'regional';
export const baseStorageKey = (name: BaseName): string => `flare.instanceDefaults.${name}`;

let pending: Promise<UiDefaults | undefined> | undefined;

/** The current defaults, fetched once per page load; undefined when unreachable or unsupported by the server. */
export function fetchInstanceDefaults(): Promise<UiDefaults | undefined> {
	pending ??= getUiDefaults().catch(() => undefined);
	return pending;
}

export function loadBase(name: BaseName): UiDefaults {
	if (!browser) return {};
	try {
		return (JSON.parse(localStorage.getItem(baseStorageKey(name)) ?? 'null') as UiDefaults | null) ?? {};
	} catch {
		return {}; // corrupt value or storage disabled
	}
}

export function saveBase(name: BaseName, defaults: UiDefaults): void {
	if (!browser) return;
	try {
		localStorage.setItem(baseStorageKey(name), JSON.stringify(defaults));
	} catch {
		// Storage full/disabled - the defaults still apply for this session.
	}
}

async function failure(res: Response, what: string): Promise<Error> {
	let detail = '';
	try {
		detail = ((await res.json()) as { detail?: string }).detail ?? '';
	} catch {
		// Not a problem-details body - fall back to the status line.
	}
	return new Error(detail || `${what} failed: ${res.status} ${res.statusText}`);
}

export async function getUiDefaults(): Promise<UiDefaultsSetting> {
	const res = await apiFetch(`${API_BASE_URL}${PATH}`);
	if (!res.ok) throw await failure(res, `GET ${PATH}`);
	return (await res.json()) as UiDefaultsSetting;
}

export async function setUiDefaults(defaults: UiDefaults): Promise<UiDefaultsSetting> {
	const res = await apiFetch(`${API_BASE_URL}${PATH}`, {
		method: 'PUT',
		headers: { 'Content-Type': 'application/json' },
		body: JSON.stringify(defaults)
	});
	if (!res.ok) throw await failure(res, 'Saving the defaults');
	return (await res.json()) as UiDefaultsSetting;
}

export async function clearUiDefaults(): Promise<void> {
	const res = await apiFetch(`${API_BASE_URL}${PATH}`, { method: 'DELETE' });
	if (!res.ok && res.status !== 404) throw await failure(res, 'Clearing the defaults');
}
