// Client for Flare.Api's database statements endpoint (`POST /api/traces/db-statements`, see
// src/Flare.Api/Endpoints/DbStatementEndpoints.cs and DbStatementQueryBuilder.cs). Plain JSON,
// same as `n-plus-one-api.ts`: flat scalar rows, so no MemoryPack adapter to maintain.

import { API_BASE_URL, apiFetch } from './api';

export type DbStatementSort = 'P95' | 'TotalDuration' | 'CallCount' | 'ErrorCount';

export interface DbStatementStats {
	serviceName: string;
	system: string;
	/** Normalized statement, else the operation, else the span name. */
	statement: string;
	callCount: number;
	errorCount: number;
	perSecond: number;
	p50Ms: number;
	p95Ms: number;
	p99Ms: number;
	totalDurationMs: number;
	slowestTraceId: string;
	slowestSpanId: string;
}

export interface DbStatementsResponse {
	windowMinutes: number;
	statements: DbStatementStats[];
	truncated: boolean;
	services: string[];
	systems: string[];
}

export interface DbStatementsQuery {
	windowMinutes: number;
	service: string;
	system: string;
	search: string;
	sortBy: DbStatementSort;
}

export async function getDbStatements(query: DbStatementsQuery, signal?: AbortSignal): Promise<DbStatementsResponse> {
	const res = await apiFetch(`${API_BASE_URL}/api/traces/db-statements`, {
		method: 'POST',
		headers: { 'Content-Type': 'application/json' },
		body: JSON.stringify(query),
		signal
	});
	if (!res.ok) throw new Error(`Database statements query failed: ${res.status} ${res.statusText}`);
	return (await res.json()) as DbStatementsResponse;
}
