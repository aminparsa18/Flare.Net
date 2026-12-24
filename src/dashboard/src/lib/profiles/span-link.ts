// From a span to its flame graph: picks which of the span's profile series to open and
// builds a /profiles link anchored to when the samples were taken, so it still works once
// the trace is older than the page's default window.
import type { ProfiledSpan } from '#lib/profiles-api.ts';
import { withBase } from '#lib/paths.ts';
import { SERVICES_WINDOW_PRESETS } from '#lib/services/state.svelte.ts';

/** Time spent (cpu, samples) answers "why is this span slow" better than bytes allocated, however many samples each has. */
function better(a: ProfiledSpan, b: ProfiledSpan): boolean {
	const aBytes = a.sampleUnit === 'bytes';
	const bBytes = b.sampleUnit === 'bytes';
	return aBytes === bBytes ? a.sampleCount > b.sampleCount : bBytes;
}

/** Span id -> the series its link opens. The Profiles page can switch to the span's other types. */
export function primaryProfiles(rows: ProfiledSpan[]): Map<string, ProfiledSpan> {
	const result = new Map<string, ProfiledSpan>();
	for (const row of rows) {
		const current = result.get(row.spanId);
		if (!current || better(row, current)) result.set(row.spanId, row);
	}
	return result;
}

export function spanProfileHref(traceId: string, profile: ProfiledSpan): string {
	// The window's end is exclusive, and the timestamps are truncated to the millisecond.
	const end = profile.lastSeenUnixMs + 1;
	const minutes = (end - profile.firstSeenUnixMs) / 60_000;
	const preset = SERVICES_WINDOW_PRESETS.find((p) => p.minutes >= minutes) ?? SERVICES_WINDOW_PRESETS[SERVICES_WINDOW_PRESETS.length - 1];
	const q = new URLSearchParams({
		service: profile.service,
		sampleType: profile.sampleType,
		traceId,
		spanId: profile.spanId,
		window: preset.value,
		end: String(end)
	});
	return withBase(`/profiles?${q}`);
}
