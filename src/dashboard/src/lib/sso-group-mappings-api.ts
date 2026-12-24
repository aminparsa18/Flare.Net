// Client for Flare.Api's SSO group mapping rules (ADR-0292), Admin-only. Plain JSON, like `projects-api.ts`.

import { API_BASE_URL, apiFetch } from './api';
import type { UserRole } from './auth-api';

export type SsoGroupProvider = 'Entra' | 'ActiveDirectory' | 'Oidc' | 'ReverseProxy';

export interface SsoGroupMapping {
	id: string;
	provider: SsoGroupProvider;
	groupName: string;
	/** Null when the role applies to the whole instance. */
	projectId: string | null;
	role: UserRole;
}

const BASE = `${API_BASE_URL}/api/settings/sso-group-mappings`;

async function expectOk(res: Response, what: string): Promise<void> {
	if (res.ok) return;
	let detail = '';
	try {
		detail = ((await res.json()) as { detail?: string }).detail ?? '';
	} catch {
		// not a problem+json body
	}
	throw new Error(detail || `${what} failed: ${res.status} ${res.statusText}`);
}

export async function listSsoGroupMappings(signal?: AbortSignal): Promise<SsoGroupMapping[]> {
	const res = await apiFetch(BASE, { signal });
	await expectOk(res, 'GET /api/settings/sso-group-mappings');
	return ((await res.json()) as { mappings: SsoGroupMapping[] }).mappings;
}

export async function createSsoGroupMapping(mapping: Omit<SsoGroupMapping, 'id'>): Promise<SsoGroupMapping> {
	const res = await apiFetch(BASE, {
		method: 'POST',
		headers: { 'Content-Type': 'application/json' },
		body: JSON.stringify(mapping)
	});
	await expectOk(res, 'POST /api/settings/sso-group-mappings');
	return (await res.json()) as SsoGroupMapping;
}

export async function deleteSsoGroupMapping(id: string): Promise<void> {
	const res = await apiFetch(`${BASE}/${id}`, { method: 'DELETE' });
	await expectOk(res, 'DELETE /api/settings/sso-group-mappings/{id}');
}
