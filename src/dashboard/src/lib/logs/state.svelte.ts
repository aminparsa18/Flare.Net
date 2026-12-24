// Central reactive state for the Logs Explorer - one instance per page, provided via
// `logsExplorerContext` (context.ts) rather than passed as props, per this repo's
// svelte-best-practices skill ("use classes with $state fields... instead of stores",
// "consider context instead of a shared module").

import { regional } from '#lib/regional/prefs.svelte.ts';
import type { SpanFilter } from '#lib/traces-api.ts';
import {
	getLogAttributeValues,
	searchLogs,
	aggregateLogs,
	connectLiveTail,
	getLogContext,
	type LogEventDto,
	type LogFilter,
	type LiveTailStatus,
	type LiveTailConnection,
	type AttributeBag,
	type AttributeFilter,
	type BodyJsonFilter,
	type LogPostProcessFunction
} from '#lib/api.ts';
import { findCaseSuggestions, applyCaseSuggestion as applyCaseSuggestionTo, type CaseSuggestion } from '#lib/case-suggestions.ts';
import { resolveTimeRange, type TimeRangePreset, type ResolvedTimeRange } from './time-range';
import { addRecentSearch } from './recent-searches';
import { normalizeBucketWidthSeconds } from './bucket-width';
import { explorerPrefs } from '#lib/explorer/prefs.svelte.ts';

const PAGE_SIZE = 100;

/**
 * Client-side scrollback cap while live-tailing. Deliberately unrelated to
 * `LiveTailOptions.SubscriberChannelCapacity` (500, server-side, per-connection) - that's
 * how many *undelivered* messages the server buffers before reporting drops; this is how
 * much history the browser keeps on screen. Don't "fix" these into one number.
 */
const LIVE_CAP = 2000; // default; Settings > Explorer overrides it (explorerPrefs.liveBuffer)

/**
 * Client-side cap on accumulated non-live pagination (`loadMore`), same idea as
 * `LIVE_CAP` but sized for deliberate scroll-back browsing rather than a live firehose -
 * a long research session paging through a high-volume time range would otherwise grow
 * `events` (and the DOM spacer height VirtualList gives the browser) without bound.
 * Trimmed from the *front* (the newest-loaded end) once exceeded, mirroring
 * `#prependLive`'s "evict from whichever end isn't where growth is happening" - by the
 * time accumulated history is this deep, the newest rows from before the scroll-back
 * session started are the least likely to still matter.
 */
const PAGINATION_CAP = 5000;

/** Initial before/after size for LogsExplorerState.openContext - mirrors LogContextQueryBuilder.DefaultSize server-side. */
const CONTEXT_PAGE_SIZE = 50;

/** "Load earlier"/"Load later" grows a direction's size by this much per click, capped at CONTEXT_MAX - mirrors LogContextQueryBuilder.MaxSize server-side. */
const CONTEXT_MAX = 200;

/**
 * The Logs Explorer's "Trace spans" filter: keep only logs of traces that contain at least
 * one span matching all the set fields - see `LogFilter.traceSpanFilter`. All fields empty
 * means inactive.
 */
export interface TraceSpanFilterState {
	services: string[];
	errorsOnly: boolean;
	spanName: string;
	/** Spans at least this long, in milliseconds; null = no minimum. */
	minDurationMs: number | null;
}

export function emptyTraceSpanFilter(): TraceSpanFilterState {
	return { services: [], errorsOnly: false, spanName: '', minDurationMs: null };
}

export function isTraceSpanFilterActive(f: TraceSpanFilterState): boolean {
	return f.services.length > 0 || f.errorsOnly || f.spanName.trim() !== '' || f.minDurationMs != null;
}

function toTraceSpanFilter(f: TraceSpanFilterState): SpanFilter {
	const span: SpanFilter = {};
	if (f.services.length) span.services = [...f.services];
	if (f.errorsOnly) span.statusCodes = ['STATUS_CODE_ERROR'];
	if (f.spanName.trim()) span.names = [f.spanName.trim()];
	if (f.minDurationMs != null) span.minDurationNano = Math.round(f.minDurationMs * 1_000_000);
	return span;
}

export interface LogsFilterState {
	timeRangePreset: TimeRangePreset;
	customRange: { from: Date; to: Date } | null;
	services: string[];
	/** Instrumentation scope names (the .NET logger category) - exact, or a prefix when ending in `*`. See `LogFilter.scopeNames`. */
	scopeNames: string[];
	/** Logs of traces containing a matching span - see `TraceSpanFilterState`. */
	traceSpan: TraceSpanFilterState;
	severityNumbers: number[];
	search: string;
	/** Also match `search` against attribute/resource values (opt-in - full-column scan). */
	searchAllFields: boolean;
	/** Exact PatternId match - set only via applyPatternIdFilter (the Patterns view's "View examples" drill-down), never part of a saved view. */
	patternId: string;
	/** Exact TraceId match - set only via applyTraceIdFilter (EventDetailSheet's "Logs for this trace"), never part of a saved view, same reasoning as patternId. */
	traceId: string;
	/**
	 * Exact attribute-value match - set only via applyDeepLinkFilter (the "View related
	 * logs" action on a Metrics chart, see MetricChart.svelte), same "sticky filter, not
	 * part of a saved view" reasoning as patternId above.
	 */
	attribute: AttributeFilter | null;
	/**
	 * User-built attribute filters (AttributeFiltersRow.svelte's expandable builder
	 * section) - ANDed together and with `attribute` above (see buildFilter). Unlike
	 * `attribute`, this one *is* part of a saved view: it's an ordinary, editable filter
	 * control, not a one-off drill-down.
	 */
	attributeFilters: AttributeFilter[];
	/**
	 * User-built JSON-path filters into `Body` (BodyJsonFiltersRow.svelte's expandable
	 * builder section) - ANDed together with everything else (see buildFilter). Same
	 * "ordinary, editable, part of a saved view" status as `attributeFilters`.
	 */
	bodyJsonFilters: BodyJsonFilter[];
	/**
	 * Chain of app-side transforms (clamp/absolute/log/cumulative-sum, EWMA/median
	 * smoothing) applied server-side to VolumeChart's bucket counts - the Logs-explorer
	 * counterpart to `MetricsFilterState.postProcessFunctions` (ADR-0038/0039, extended to
	 * Logs by ADR-0041). A display preference on the volume chart, not a content filter -
	 * same "real display preference, carried through a saved view but not `hasActiveFilters`/
	 * `resetFilters`" category that field's own doc comment documents for Metrics.
	 */
	postProcessFunctions: LogPostProcessFunction[];
	/**
	 * Fixed-offset ("this time last week") overlay on VolumeChart, re-running its
	 * `/api/logs/aggregate` fetch at `now - timeShiftSeconds` and drawing the result as a
	 * dashed line over the bars - the Logs-explorer counterpart to
	 * `MetricsFilterState.timeShiftSeconds` (ADR-0040, extended to Logs by ADR-0042).
	 * `null` = off. Same display-preference category as `postProcessFunctions` immediately
	 * above: carried through a saved view but excluded from `hasActiveFilters`/
	 * `resetFilters`, and set via its own setter (`setTimeShiftSeconds`) rather than
	 * `applyFilterChange` since it doesn't change what the log table searches for. Unlike
	 * Metrics' compare-mode switch, Logs has no existing overlay control to be mutually
	 * exclusive with, so there's no clearing to do here.
	 */
	timeShiftSeconds: number | null;
	/**
	 * How many lines of the Message column each LogTable row shows (1 = today's single
	 * truncated line). Same display-preference category as `timeShiftSeconds` above:
	 * carried through a saved view, excluded from `hasActiveFilters`/`resetFilters`, and
	 * set via its own setter since it doesn't change what gets searched. A fixed line
	 * count rather than an open-ended "wrap everything" mode because VirtualList assumes
	 * one uniform row height - see `logRowHeight`.
	 */
	maxLinesPerRow: number;
	/**
	 * Whether LogTable shows its Time / Message columns (e.g. hide the body when only
	 * Level/Service matter). Same display-preference category as `maxLinesPerRow`:
	 * carried through a saved view, excluded from `hasActiveFilters`/`resetFilters`, and
	 * set via its own setter since it doesn't change what gets searched.
	 */
	showTimestampColumn: boolean;
	showBodyColumn: boolean;
	/**
	 * JSON body paths (BodyJsonFilter path syntax, e.g. `order.id`) LogTable shows as extra
	 * columns, extracted client-side from each already-loaded body. Display-preference
	 * category as `showBodyColumn`.
	 */
	bodyColumns: string[];
	/**
	 * Attribute VolumeChart splits its bars by (stacked, one series per value - see
	 * `LogAggregateRequest.cs`'s `GroupByAttributeKey`), set from an event's attribute row
	 * via `setVolumeGroupBy`. `null` = one ungrouped series. Same display-preference
	 * category as `timeShiftSeconds`: carried through a saved view, excluded from
	 * `hasActiveFilters`/`resetFilters`, and never re-runs the log search.
	 */
	volumeGroupBy: VolumeGroupBy | null;
	/**
	 * User-chosen VolumeChart bucket width in seconds (IntervalMenu), or `null` for the
	 * auto-pick - see `resolveBucketWidthSeconds` for how it's clamped against the range.
	 * Same display-preference category as `volumeGroupBy`.
	 */
	bucketWidthSeconds: number | null;
}

/** One attribute (bag + key) VolumeChart can stack its bars by - see `LogsFilterState.volumeGroupBy`. `bag: 'BodyJson'` instead groups by a JSON body field, with `key` the dot-separated path. */
export interface VolumeGroupBy {
	bag: AttributeBag | 'BodyJson';
	key: string;
}

function normalizeVolumeGroupBy(value: unknown): VolumeGroupBy | null {
	if (value == null || typeof value !== 'object') return null;
	const { bag, key } = value as Partial<VolumeGroupBy>;
	if (typeof key !== 'string' || key.trim() === '') return null;
	return { bag: bag === 'Resource' || bag === 'Scope' || bag === 'BodyJson' ? bag : 'Log', key };
}

/** The choices LogsToolbar's "Lines" menu offers - also the whitelist `applySavedViewState` normalizes an untrusted saved payload against. */
export const MAX_LINES_PER_ROW_OPTIONS = [1, 2, 3, 5, 10] as const;

/** Row height (px) for a given line count: 20px per `text-sm` line plus LogRow's 6px top/bottom padding - 1 line gives the original 32px row. */
export function logRowHeight(lines: number): number {
	return 12 + 20 * lines;
}

/** Caps the extra columns so the grid can't outgrow the row; untrusted saved payloads are filtered to unique non-empty strings. */
export const MAX_BODY_COLUMNS = 4;

function normalizeBodyColumns(value: unknown): string[] {
	if (!Array.isArray(value)) return [];
	const paths = value.filter((v): v is string => typeof v === 'string' && v.trim() !== '').map((v) => v.trim());
	return [...new Set(paths)].slice(0, MAX_BODY_COLUMNS);
}

function normalizeMaxLinesPerRow(value: unknown): number {
	return (MAX_LINES_PER_ROW_OPTIONS as readonly unknown[]).includes(value) ? (value as number) : 1;
}

/**
 * JSON-safe mirror of `LogsFilterState` (a saved view's `state` payload for `pageType:
 * 'Logs'`) - identical except `customRange` uses ISO strings instead of `Date` objects,
 * since `Date` doesn't survive a JSON round-trip through Flare.Api's opaque
 * `JsonElement` storage. See `LogsExplorerState.toSavedViewState`/`applySavedViewState`.
 */
export interface LogsSavedViewState {
	timeRangePreset: TimeRangePreset;
	customRange: { from: string; to: string } | null;
	services: string[];
	/** Read-only on restore (never written by `toSavedViewState`) - set by hand-built deep links such as SpanDetailSheet's "Open in Logs Explorer". */
	traceId?: string;
	/** Optional (unlike `services`) - saved views written before this field existed simply lack it; `applySavedViewState` falls back to `[]`. */
	scopeNames?: string[];
	/** Optional for the same reason as `scopeNames` - older saved views fall back to inactive. */
	traceSpan?: TraceSpanFilterState;
	severityNumbers: number[];
	search: string;
	/** Optional - saved views written before this field existed fall back to body-only search. */
	searchAllFields?: boolean;
	attributeFilters: AttributeFilter[];
	bodyJsonFilters: BodyJsonFilter[];
	postProcessFunctions: LogPostProcessFunction[];
	timeShiftSeconds: number | null;
	/** Optional (unlike the rest) - saved views written before this field existed simply lack it; `applySavedViewState` falls back to 1. */
	maxLinesPerRow?: number;
	/** Optional for the same reason as `maxLinesPerRow` - older saved views fall back to shown. */
	showTimestampColumn?: boolean;
	showBodyColumn?: boolean;
	/** Optional for the same reason as `maxLinesPerRow` - older saved views fall back to none. */
	bodyColumns?: string[];
	/** Optional for the same reason as `maxLinesPerRow` - older saved views fall back to ungrouped. */
	volumeGroupBy?: VolumeGroupBy | null;
	/** Optional for the same reason as `maxLinesPerRow` - older saved views fall back to auto. */
	bucketWidthSeconds?: number | null;
}

/**
 * A saved view's `state` payload (untrusted - it came back through a `JsonElement`, so
 * defensively narrowed) as a full `LogsFilterState`. Pure, so a dashboard panel that only
 * needs the filter (the country map) can build one without a `LogsExplorerState` and the
 * search it runs on every filter change.
 */
export function filterStateFromSavedView(state: unknown): LogsFilterState {
	const s = (state ?? {}) as Partial<LogsSavedViewState>;
	return {
		timeRangePreset: s.timeRangePreset ?? '1h',
		customRange: s.customRange ? { from: new Date(s.customRange.from), to: new Date(s.customRange.to) } : null,
		services: s.services ?? [],
		scopeNames: s.scopeNames ?? [],
		traceSpan: s.traceSpan ? { ...emptyTraceSpanFilter(), ...s.traceSpan } : emptyTraceSpanFilter(),
		severityNumbers: s.severityNumbers ?? [],
		search: s.search ?? '',
		searchAllFields: s.searchAllFields ?? false,
		patternId: '', // never part of a saved view - see LogsFilterState.patternId's remarks
		traceId: s.traceId ?? '', // only ever set by deep links, see LogsSavedViewState.traceId
		attribute: null, // never part of a saved view - see LogsFilterState.attribute's own remarks
		attributeFilters: s.attributeFilters ?? [],
		bodyJsonFilters: s.bodyJsonFilters ?? [],
		postProcessFunctions: s.postProcessFunctions ?? [],
		timeShiftSeconds: s.timeShiftSeconds ?? null,
		maxLinesPerRow: normalizeMaxLinesPerRow(s.maxLinesPerRow),
		showTimestampColumn: s.showTimestampColumn !== false,
		showBodyColumn: s.showBodyColumn !== false,
		bodyColumns: normalizeBodyColumns(s.bodyColumns),
		volumeGroupBy: normalizeVolumeGroupBy(s.volumeGroupBy),
		bucketWidthSeconds: normalizeBucketWidthSeconds(s.bucketWidthSeconds)
	};
}

/** The wire `LogFilter` for `f` over `range` - see `LogsExplorerState.buildFilter`. */
export function buildLogFilter(f: LogsFilterState, range: ResolvedTimeRange | null, attributeFiltersOverride?: AttributeFilter[]): LogFilter {
	const filter: LogFilter = {};
	if (range) {
		filter.from = range.from;
		filter.to = range.to;
	}
	if (f.services.length) filter.services = [...f.services];
	if (f.scopeNames.length) filter.scopeNames = [...f.scopeNames];
	if (isTraceSpanFilterActive(f.traceSpan)) filter.traceSpanFilter = toTraceSpanFilter(f.traceSpan);
	if (f.severityNumbers.length) filter.severityNumbers = [...f.severityNumbers];
	if (f.search.trim()) {
		filter.search = f.search.trim();
		if (f.searchAllFields) filter.searchAllFields = true;
	}
	if (f.patternId) filter.patternId = f.patternId;
	if (f.traceId) filter.traceId = f.traceId;
	// The deep-link `attribute` (if any) always leads, followed by the user-built
	// `attributeFilters` - order doesn't affect matching (every entry is ANDed - see
	// LogFilterSqlBuilder.Build/LogFilterMatcher.Matches), it's just a stable order for
	// the resulting parameter names.
	const attributes = [...(f.attribute ? [f.attribute] : []), ...(attributeFiltersOverride ?? f.attributeFilters)];
	if (attributes.length) filter.attributes = attributes;
	if (f.bodyJsonFilters.length) filter.bodyJsonFilters = [...f.bodyJsonFilters];
	return filter;
}

export class LogsExplorerState {
	filter = $state<LogsFilterState>({
		timeRangePreset: regional.defaultRanges.logs,
		customRange: null,
		services: [],
		scopeNames: [],
		traceSpan: emptyTraceSpanFilter(),
		severityNumbers: [],
		search: '',
		searchAllFields: false,
		patternId: '',
		traceId: '',
		attribute: null,
		attributeFilters: [],
		bodyJsonFilters: [],
		postProcessFunctions: [],
		timeShiftSeconds: null,
		maxLinesPerRow: explorerPrefs.linesPerRow,
		showTimestampColumn: explorerPrefs.showTimeColumn,
		showBodyColumn: explorerPrefs.showMessageColumn,
		bodyColumns: [],
		volumeGroupBy: null,
		bucketWidthSeconds: explorerPrefs.bucketWidthSeconds
	});

	/** Human-readable label for filter.patternId (the pattern's template text) - UI-only, set by applyPatternIdFilter, never sent to the server (LogFilter carries only the id). */
	patternFilterLabel = $state<string | null>(null);

	/** Logs Explorer opens in live mode by default - see +page.svelte's onMount, which calls
	 *  startLiveTail() instead of runSearch() when this is true at mount time. */
	live = $state(explorerPrefs.liveByDefault);
	connectionStatus = $state<LiveTailStatus>('closed');
	droppedCount = $state(0);

	/**
	 * The Logs "context" view/permalink (LogContextSheet.svelte) - independent of
	 * `events`/`selectedEventId` below: it's fetched fresh from `/api/logs/context` for
	 * one anchor event, unfiltered, and can be opened for an event that isn't (or is no
	 * longer) part of the current search results at all - e.g. a shared `?context=`/`?ts=`
	 * link opened cold, see `openContextFromDeepLink`. Null when the sheet is closed.
	 * Declared before `selectedEvent` below, which reads it - TypeScript's class-field
	 * "used before initialization" check is (correctly) order-sensitive even though the
	 * actual `$derived` access is always lazy.
	 */
	contextView = $state<{
		anchorEventId: string;
		anchorTimestamp: string;
		events: LogEventDto[];
		hasMoreBefore: boolean;
		hasMoreAfter: boolean;
		/** Resource attribute the neighbors were scoped to by `contextSameSource`; null when unscoped. */
		sourceKey: string | null;
		sourceValue: string | null;
	} | null>(null);
	/** "Same source" toggle in LogContextSheet - resets to global when the sheet closes. */
	contextSameSource = $state(false);
	contextLoading = $state(false);
	/** Which end is mid-"Load more" - at most one at a time (both buttons disable while either is set). */
	contextLoadingMore = $state<'before' | 'after' | null>(null);
	contextError = $state<string | null>(null);

	// Every update below is a wholesale reassignment (fresh search, page append, or live
	// prepend via `[event, ...events]`) - never an in-place mutation of an existing
	// LogEventDto - so $state.raw skips deep-proxying each event (and its three
	// attribute-bag records) for zero fine-grained-reactivity benefit.
	events = $state.raw<LogEventDto[]>([]);
	/** "Did you mean..." case-variant replacements for an empty result - see `#lib/case-suggestions.ts`. */
	caseSuggestions = $state.raw<CaseSuggestion[]>([]);
	nextCursor = $state<string | null>(null);

	loading = $state(false);
	loadingMore = $state(false);
	error = $state<string | null>(null);

	selectedEventId = $state<string | null>(null);
	// Falls back to contextView's events (not just `events`, the main search-results page)
	// so a row clicked inside LogContextSheet - which can easily show an event that isn't
	// part of the current search at all - still opens in EventDetailSheet. That in turn
	// lets a viewer re-open "View context" from there to re-center on a different anchor,
	// browsing outward link by link.
	selectedEvent = $derived(
		this.events.find((e) => e.eventId === this.selectedEventId) ??
			this.contextView?.events.find((e) => e.eventId === this.selectedEventId) ??
			null
	);

	/** Position of the open event in the main results list; -1 when closed or opened from the context view. */
	selectedIndex = $derived(
		this.selectedEventId === null ? -1 : this.events.findIndex((e) => e.eventId === this.selectedEventId)
	);

	/**
	 * Moves the detail drawer to the adjacent row in `events` (+1 = next/older, -1 = previous).
	 * Stepping past the loaded end fetches the next page first. No-op for a context-view event.
	 */
	async selectAdjacent(delta: 1 | -1): Promise<void> {
		const i = this.selectedIndex;
		if (i < 0) return;
		let target = i + delta;
		if (target >= this.events.length) {
			await this.loadMore();
			if (target >= this.events.length) return;
			// loadMore may have evicted rows from the front; re-anchor on the open event.
			target = this.selectedIndex + delta;
		}
		const next = this.events[target];
		if (next) this.selectedEventId = next.eventId;
	}

	/**
	 * Set by VolumeChart when a histogram bar is clicked - narrows what the log table
	 * searches for without touching `filter.timeRangePreset`/`customRange`. Those two stay
	 * "the window VolumeChart itself renders", so clicking a bar filters the logs to that
	 * bucket while the histogram keeps showing the same bars (just highlighting the one
	 * that's now selected) instead of re-fetching a zoomed-in, second-resolution chart.
	 */
	selectedBucketRange = $state<{ from: string; to: string } | null>(null);

	/**
	 * The Logs "context" view/permalink (LogContextSheet.svelte) - independent of
	 * `events`/`selectedEventId` above: it's fetched fresh from `/api/logs/context` for
	 * one anchor event, unfiltered, and can be opened for an event that isn't (or is no
	 * longer) part of the current search results at all - e.g. a shared `?context=`/`?ts=`
	 * link opened cold, see `openContextFromDeepLink`. Null when the sheet is closed.
	 */
	// The API has no "list distinct services" endpoint, so the toolbar's service filter
	// sources its options from a one-off broad aggregate (GroupBy: Service) instead -
	// independent of the current filter/time-range so switching ranges never empties the
	// picklist. Refreshed occasionally (not on every keystroke), not a live subscription.
	knownServices = $state.raw<string[]>([]);

	/** Same idea as `knownServices`, for the toolbar's Scope filter (GroupBy: Scope) - loaded lazily when that popover opens rather than on page load, since most sessions never touch it. */
	knownScopes = $state.raw<string[]>([]);

	#seenIds = new Set<string>();
	#connection: LiveTailConnection | null = null;
	#searchAbort: AbortController | null = null;

	// Current before/after sizes for the open contextView, grown by loadMoreContext{Before,After}
	// and re-sent as-is on every refetch (see openContext's remarks on why "load more" always
	// re-fetches the whole window from the same anchor rather than paginating incrementally).
	#contextBefore = CONTEXT_PAGE_SIZE;
	#contextAfter = CONTEXT_PAGE_SIZE;
	#contextAbort: AbortController | null = null;

	/**
	 * Dedupes a freshly-fetched page against `#seenIds` (cross-page duplicates - e.g. a
	 * cursor boundary re-returning the last row of the previous page) *and* against itself
	 * (same-page duplicates - e.g. Flare.Api/ClickHouse occasionally returning two rows
	 * sharing an eventId, most likely from at-least-once OTLP ingestion). The `!seenIds.has`
	 * filter alone only catches the cross-page case: two same-ID rows arriving in the same
	 * `res.events` array both pass it (neither is in `seenIds` *yet*), landing in `events`
	 * with an identical key - which is exactly what trips Svelte's each_key_duplicate on the
	 * keyed {#each} in VirtualList. Mutates `seenIds` in place as it goes so a same-page
	 * duplicate's second occurrence is rejected too, not just future pages' repeats.
	 */
	#dedupeAgainstSeen(events: LogEventDto[]): LogEventDto[] {
		const fresh: LogEventDto[] = [];
		for (const e of events) {
			if (this.#seenIds.has(e.eventId)) continue;
			this.#seenIds.add(e.eventId);
			fresh.push(e);
		}
		return fresh;
	}

	/**
	 * Builds a LogFilter from the current service/severity/search selection plus an
	 * explicit time range (or none). Shared by search/load-more (resolved preset range),
	 * live-tail subscribe (no range - the tail endpoint ignores from/to anyway), and
	 * VolumeChart (its own bucket-aware range) so "how the non-time filters map to the
	 * wire shape" lives in exactly one place.
	 *
	 * @param attributeFiltersOverride Substituted for `this.filter.attributeFilters` when
	 * given - used by AttributeFiltersRow's value autocomplete, which needs everything
	 * *except* the one row it's fetching suggestions for: including that row's own
	 * (still-being-typed, possibly value-less) filter would self-scope the suggestion
	 * query to events already matching a value that hasn't been picked yet, live-verified
	 * to silently return zero suggestions the moment a key is entered (see git history for
	 * the incident this comment documents).
	 */
	buildFilter(range: ResolvedTimeRange | null, attributeFiltersOverride?: AttributeFilter[]): LogFilter {
		return buildLogFilter(this.filter, range, attributeFiltersOverride);
	}

	#resolvedRange(): ResolvedTimeRange | null {
		if (this.selectedBucketRange) return this.selectedBucketRange;
		return resolveTimeRange(this.filter.timeRangePreset, this.filter.customRange ?? undefined);
	}

	/** Public wrapper around #resolvedRange - the window the log table is *currently* searching (respects a VolumeChart bucket-click selection, unlike VolumeChart's own fetch). Used by PatternsModal so "patterns" means "patterns within what I'm currently looking at". */
	currentRange(): ResolvedTimeRange | null {
		return this.#resolvedRange();
	}

	/** One-off, wide-window (7d), single-bucket aggregate just to enumerate service names via `groupKey`. */
	async loadKnownServices(): Promise<void> {
		try {
			const to = new Date();
			const from = new Date(to.getTime() - 7 * 24 * 60 * 60 * 1000);
			const res = await aggregateLogs({
				filter: { from: from.toISOString(), to: to.toISOString() },
				bucketWidthSeconds: 7 * 24 * 60 * 60,
				groupBy: 'Service'
			});
			this.knownServices = [...new Set(res.buckets.map((b) => b.groupKey).filter((k): k is string => !!k))].sort();
		} catch {
			// Non-critical - the service filter just shows fewer/no options until a retry.
		}
	}

	/** `loadKnownServices`' counterpart for `knownScopes` - same wide 7-day, single-bucket, filter-independent aggregate. */
	async loadKnownScopes(): Promise<void> {
		try {
			const to = new Date();
			const from = new Date(to.getTime() - 7 * 24 * 60 * 60 * 1000);
			const res = await aggregateLogs({
				filter: { from: from.toISOString(), to: to.toISOString() },
				bucketWidthSeconds: 7 * 24 * 60 * 60,
				groupBy: 'Scope'
			});
			this.knownScopes = [...new Set(res.buckets.map((b) => b.groupKey).filter((k): k is string => !!k))].sort();
		} catch {
			// Non-critical - the scope filter still accepts typed names/prefixes without suggestions.
		}
	}

	async runSearch(): Promise<void> {
		this.#searchAbort?.abort();
		const abort = new AbortController();
		this.#searchAbort = abort;

		this.loading = true;
		this.error = null;
		this.caseSuggestions = [];
		try {
			const res = await searchLogs(
				{ filter: this.buildFilter(this.#resolvedRange()), pageSize: PAGE_SIZE, includeSpanDuration: true },
				abort.signal
			);
			if (abort.signal.aborted) return;
			this.#seenIds = new Set();
			this.events = this.#dedupeAgainstSeen(res.events);
			this.nextCursor = res.nextCursor;
			if (this.events.length === 0) void this.#loadCaseSuggestions(abort.signal);
		} catch (err) {
			if (abort.signal.aborted) return;
			this.error = err instanceof Error ? err.message : String(err);
		} finally {
			if (!abort.signal.aborted) this.loading = false;
		}
	}

	/** Best-effort: only runs for an empty result with user-built Equals/In attribute filters; failures leave no suggestions. */
	async #loadCaseSuggestions(signal: AbortSignal): Promise<void> {
		const filters = this.filter.attributeFilters;
		if (filters.length === 0) return;
		const range = this.#resolvedRange();
		const suggestions = await findCaseSuggestions(filters, async (index, prefix, limit) => {
			const rest = filters.filter((_, i) => i !== index);
			const f = filters[index];
			const res = await getLogAttributeValues({ filter: this.buildFilter(range, rest), bag: f.bag, key: f.key, prefix, limit }, signal);
			return res.values;
		});
		if (!signal.aborted) this.caseSuggestions = suggestions;
	}

	/** Swaps the mistyped-case value for the suggested one and re-runs the search. */
	applyCaseSuggestion(s: CaseSuggestion): void {
		this.setAttributeFilters(applyCaseSuggestionTo(this.filter.attributeFilters, s));
	}

	async loadMore(): Promise<void> {
		if (!this.nextCursor || this.loadingMore || this.live) return;
		this.loadingMore = true;
		try {
			const res = await searchLogs({
				filter: this.buildFilter(this.#resolvedRange()),
				cursor: this.nextCursor,
				pageSize: PAGE_SIZE,
				includeSpanDuration: true
			});
			const fresh = this.#dedupeAgainstSeen(res.events);
			const next = [...this.events, ...fresh];
			// See PAGINATION_CAP's remarks - trims from the front (newest-loaded end),
			// symmetric with #prependLive trimming from the back.
			if (next.length > PAGINATION_CAP) {
				const evicted = next.splice(0, next.length - PAGINATION_CAP);
				for (const e of evicted) this.#seenIds.delete(e.eventId);
			}
			this.events = next;
			this.nextCursor = res.nextCursor;
		} catch (err) {
			this.error = err instanceof Error ? err.message : String(err);
		} finally {
			this.loadingMore = false;
		}
	}

	/** Called by every filter setter (time range, services, severities, search). */
	applyFilterChange(): void {
		if (this.live) {
			this.events = [];
			this.nextCursor = null;
			this.#seenIds = new Set();
			this.#connection?.subscribe(this.buildFilter(null));
		} else {
			void this.runSearch();
		}
	}

	setTimeRangePreset(preset: TimeRangePreset): void {
		if (this.live) return; // toolbar disables this control while live; defensive no-op
		this.selectedBucketRange = null; // manually picking a range supersedes a bar-click selection
		this.filter.timeRangePreset = preset;
		if (preset !== 'custom') this.filter.customRange = null;
		this.applyFilterChange();
	}

	setCustomRange(range: { from: Date; to: Date }): void {
		if (this.live) return;
		this.selectedBucketRange = null;
		this.filter.timeRangePreset = 'custom';
		this.filter.customRange = range;
		this.applyFilterChange();
	}

	/**
	 * Sets the window to `center` ± `halfMs` - the "Around a time" picker mode and the "Show
	 * ±5m around this" row action. Unlike setCustomRange it also exits live mode (pivoting
	 * from "now" to "what happened back then", same as focusBucketRange) and drops any
	 * bar-click selection.
	 */
	focusAround(range: { from: Date; to: Date }): void {
		if (this.live) this.setLive(false);
		this.setCustomRange(range);
	}

	/**
	 * Shifts the current time window backward (-1) or forward (+1) by its own duration -
	 * "Last 7 days" panned back becomes the 7 days before that, same back/forward arrows
	 * Seq's toolbar has next to its range picker. Lands on an explicit custom range (like
	 * setCustomRange) rather than staying on the original preset: a shifted "Last 7 days"
	 * isn't "the last 7 days" any more, and re-resolving that preset on the next search
	 * would just snap straight back to now. No-op while live (the control is hidden
	 * entirely - see TimeRangePicker) or when the current selection has no concrete
	 * duration to shift by (an 'all time' window, or 'custom' with no dates picked yet).
	 */
	shiftTimeRange(direction: -1 | 1): void {
		if (this.live) return;
		if (this.filter.timeRangePreset === 'all') return;
		const range = resolveTimeRange(this.filter.timeRangePreset, this.filter.customRange ?? undefined);
		if (!range) return;
		const fromMs = new Date(range.from).getTime();
		const toMs = new Date(range.to).getTime();
		const durationMs = toMs - fromMs;
		if (durationMs <= 0) return;
		const delta = durationMs * direction;
		this.setCustomRange({ from: new Date(fromMs + delta), to: new Date(toMs + delta) });
	}

	/**
	 * Narrows the log search to a specific window - used by VolumeChart when a histogram
	 * bar is clicked ("something went wrong around 10:23" -> click the spike -> see exactly
	 * what happened). Deliberately leaves `filter.timeRangePreset`/`customRange` alone:
	 * those define the window VolumeChart itself renders, so a bar click filters the logs
	 * without the chart re-fetching a zoomed-in, second-resolution view of its own bar -
	 * see `selectedBucketRange`. Works even while live (exits live mode itself, since the
	 * whole point is pivoting from "what's happening now" to "what happened back then").
	 */
	focusBucketRange(range: { from: Date; to: Date }): void {
		this.selectedBucketRange = { from: range.from.toISOString(), to: range.to.toISOString() };
		if (this.live) {
			this.live = false;
			this.#connection?.pause(); // keep the socket warm rather than reconnecting next time, same as setLive(false)
		}
		this.applyFilterChange();
	}

	/** Clears a VolumeChart bar-click selection, reverting the log search to the plain filter/time-range. */
	clearSelectedBucket(): void {
		if (!this.selectedBucketRange) return;
		this.selectedBucketRange = null;
		this.applyFilterChange();
	}

	setServices(services: string[]): void {
		this.selectedBucketRange = null;
		this.filter.services = services;
		this.applyFilterChange();
	}

	setScopeNames(scopeNames: string[]): void {
		this.selectedBucketRange = null;
		this.filter.scopeNames = scopeNames;
		this.applyFilterChange();
	}

	/** Sets the trace-span filter. Live tail can't evaluate it (no spans in memory), so activating it leaves live mode. */
	setTraceSpanFilter(traceSpan: TraceSpanFilterState): void {
		this.selectedBucketRange = null;
		this.filter.traceSpan = traceSpan;
		if (this.live && isTraceSpanFilterActive(traceSpan)) {
			this.live = false;
			this.#connection?.pause();
		}
		this.applyFilterChange();
	}

	/** Wholesale-replaces the user-built attribute filters (AttributeFiltersRow.svelte) - called on every row add/remove/edit, same "one setter, caller passes the full next array" shape as setServices/setSeverityNumbers. */
	setAttributeFilters(attributeFilters: AttributeFilter[]): void {
		this.selectedBucketRange = null;
		this.filter.attributeFilters = attributeFilters;
		this.applyFilterChange();
	}

	/**
	 * EventDetailSheet's per-attribute "filter for / filter out value" actions - appends an
	 * Equals (or NotEquals, when `exclude`) filter to the user-built attribute filters,
	 * first dropping any existing Equals/NotEquals filter on the same bag+key+value so
	 * clicking the same action twice doesn't stack a duplicate and flipping for<->out
	 * replaces rather than contradicts it.
	 */
	addAttributeValueFilter(bag: AttributeBag, key: string, value: string, exclude: boolean): void {
		const rest = this.filter.attributeFilters.filter(
			(f) => !(f.bag === bag && f.key === key && f.value === value && ((f.operator ?? 'Equals') === 'Equals' || f.operator === 'NotEquals'))
		);
		this.setAttributeFilters([...rest, { bag, key, value, operator: exclude ? 'NotEquals' : 'Equals' }]);
	}

	/** Wholesale-replaces the user-built JSON-path filters into Body (BodyJsonFiltersRow.svelte) - same "one setter, caller passes the full next array" shape as setAttributeFilters. */
	setBodyJsonFilters(bodyJsonFilters: BodyJsonFilter[]): void {
		this.selectedBucketRange = null;
		this.filter.bodyJsonFilters = bodyJsonFilters;
		this.applyFilterChange();
	}

	/**
	 * Replaces the whole post-processing chain (see `LogsFilterState.postProcessFunctions`'s
	 * remarks) - called by `LogsFunctionsPopover`'s apply()/clear(). Deliberately doesn't
	 * touch `selectedBucketRange` or call `applyFilterChange` the way the content-filter
	 * setters above do: it's a display transform on VolumeChart's own bucket counts, not a
	 * change to what the log table searches for, so it doesn't re-run `runSearch`/live-tail
	 * - VolumeChart's own `$effect` picks up the change and re-fetches `/api/logs/aggregate`
	 * with the new chain.
	 */
	setPostProcessFunctions(functions: LogPostProcessFunction[]): void {
		this.filter.postProcessFunctions = functions;
	}

	/**
	 * Sets/clears the time-shift overlay's fixed offset - called by `LogsTimeShiftPopover`'s
	 * apply()/clear(). Same "display transform, not a content filter" treatment as
	 * `setPostProcessFunctions` immediately above: doesn't touch `selectedBucketRange` or
	 * call `applyFilterChange`, since VolumeChart's own `$effect` picks up the change and
	 * re-fetches the overlay itself.
	 */
	setTimeShiftSeconds(seconds: number | null): void {
		this.filter.timeShiftSeconds = seconds;
	}

	/** Sets how many Message-column lines each LogTable row shows - a pure display change, so (like `setTimeShiftSeconds`) no `applyFilterChange`/re-search. */
	setMaxLinesPerRow(lines: number): void {
		this.filter.maxLinesPerRow = normalizeMaxLinesPerRow(lines);
	}

	/** Shows/hides LogTable's Time and Message columns - display-only, same no-re-search shape as `setMaxLinesPerRow`. */
	setColumnVisibility(column: 'timestamp' | 'body', visible: boolean): void {
		if (column === 'timestamp') this.filter.showTimestampColumn = visible;
		else this.filter.showBodyColumn = visible;
	}

	/** Sets the JSON body paths shown as extra LogTable columns - display-only, no re-search. */
	setBodyColumns(paths: string[]): void {
		this.filter.bodyColumns = normalizeBodyColumns(paths);
	}

	/** Stacks VolumeChart's bars by one attribute's values (`null` clears it) - a display change on the chart only, so (like `setTimeShiftSeconds`) no `applyFilterChange`/re-search; VolumeChart's own `$effect` re-fetches. */
	setVolumeGroupBy(groupBy: VolumeGroupBy | null): void {
		this.filter.volumeGroupBy = normalizeVolumeGroupBy(groupBy);
	}

	/** Sets VolumeChart's bucket width (`null` = auto) - chart-only, same no-re-search shape as `setVolumeGroupBy`. */
	setBucketWidthSeconds(seconds: number | null): void {
		this.filter.bucketWidthSeconds = normalizeBucketWidthSeconds(seconds);
	}

	setSeverityNumbers(severityNumbers: number[]): void {
		this.selectedBucketRange = null;
		this.filter.severityNumbers = severityNumbers;
		this.applyFilterChange();
	}

	/** Not debounced here - the toolbar's search input owns debounce timing before calling this.
	 *  This is also the one and only place a search "commits" (see recent-searches.ts), so
	 *  CommandPalette's history-tracking lives here rather than duplicated at each call site. */
	setSearch(search: string): void {
		this.selectedBucketRange = null;
		this.filter.search = search;
		this.applyFilterChange();
		addRecentSearch(search);
	}

	/** Toggles whether the free-text search also covers attribute/resource values; re-runs the search only when there's text to search for. */
	setSearchAllFields(on: boolean): void {
		this.filter.searchAllFields = on;
		if (this.filter.search.trim()) {
			this.selectedBucketRange = null;
			this.applyFilterChange();
		}
	}

	/** Whether the toolbar's "Clear filters" button has anything to do - same fields `resetFilters` zeroes out. Drives that button's disabled state so it isn't a permanently-live no-op. */
	hasActiveFilters(): boolean {
		return (
			this.filter.search !== '' ||
			this.filter.services.length > 0 ||
			this.filter.scopeNames.length > 0 ||
			isTraceSpanFilterActive(this.filter.traceSpan) ||
			this.filter.severityNumbers.length > 0 ||
			this.filter.attributeFilters.length > 0 ||
			this.filter.bodyJsonFilters.length > 0 ||
			this.filter.patternId !== '' ||
			this.filter.traceId !== '' ||
			this.filter.attribute !== null
		);
	}

	/**
	 * Toolbar's "Clear filters" button - resets every content filter (search, services,
	 * severity, user-built attribute filters, and the two sticky drill-down filters
	 * pattern/attribute otherwise only dismissible via their own badge) back to default in
	 * one go. Deliberately leaves `timeRangePreset`/`customRange` and `live` alone: those
	 * are the toolbar's own primary controls, not "a filter" in the sense this button
	 * targets - same distinction `clearSelectedBucket` draws for the chart selection.
	 */
	resetFilters(): void {
		this.#clearContentFilters();
		this.applyFilterChange();
	}

	#clearContentFilters(): void {
		this.selectedBucketRange = null;
		this.filter.search = '';
		this.filter.searchAllFields = false;
		this.filter.services = [];
		this.filter.scopeNames = [];
		this.filter.traceSpan = emptyTraceSpanFilter();
		this.filter.severityNumbers = [];
		this.filter.attributeFilters = [];
		this.filter.bodyJsonFilters = [];
		this.filter.patternId = '';
		this.patternFilterLabel = null;
		this.filter.traceId = '';
		this.filter.attribute = null;
	}

	#prependLive(event: LogEventDto): void {
		if (this.#seenIds.has(event.eventId)) return; // duplicate delivery (e.g. a re-subscribe race)
		this.#seenIds.add(event.eventId);
		const next = [event, ...this.events];
		const cap = explorerPrefs.liveBuffer || LIVE_CAP;
		if (next.length > cap) {
			const evicted = next.splice(cap);
			for (const e of evicted) this.#seenIds.delete(e.eventId);
		}
		this.events = next;
	}

	#ensureConnection(): LiveTailConnection {
		if (this.#connection) return this.#connection;
		this.#connection = connectLiveTail(this.buildFilter(null), {
			onStatusChange: (status) => (this.connectionStatus = status),
			// `pause()` only *asks* the server to stop (an async "Pause" message) - it doesn't
			// close the socket, so an event already in flight (or one that beats the server's
			// own handling of the pause) can still arrive after setLive(false). Without this
			// guard that stray event would still prepend into `events` while the table is mid
			// non-live pagination, shifting every already-rendered row's index out from under
			// whichever virtualizer is rendering it.
			onEvent: (event) => {
				if (this.live) this.#prependLive(event);
			},
			onDropped: (count) => (this.droppedCount += count),
			onError: (message) => (this.error = message)
		});
		return this.#connection;
	}

	setLive(next: boolean): void {
		if (next === this.live) return;
		if (next && isTraceSpanFilterActive(this.filter.traceSpan)) return; // live tail can't evaluate a trace-span filter
		this.live = next;

		if (next) {
			this.startLiveTail();
		} else {
			this.#connection?.pause(); // keep the socket warm rather than reconnecting next time
			void this.runSearch(); // fresh static snapshot for the now-current filter
		}
	}

	/**
	 * Connects (or resumes/re-subscribes) the live-tail stream. Split out from setLive so
	 * +page.svelte's onMount can call this directly for the live-by-default initial load -
	 * setLive(true) itself is a no-op when `live` is already true (the equality guard exists
	 * for the toolbar button's toggle, not for starting up).
	 */
	startLiveTail(): void {
		this.selectedBucketRange = null;
		this.events = [];
		this.nextCursor = null;
		this.#seenIds = new Set();
		this.droppedCount = 0;
		this.error = null;
		const connection = this.#ensureConnection();
		// Lazy-connect already subscribes with the current filter on open; an
		// already-open reused connection (paused, then Live re-toggled) needs an
		// explicit re-subscribe in case the filter changed while paused, plus resume.
		connection.subscribe(this.buildFilter(null));
		connection.resume();
	}

	/** Serializes the current filter into a saved view's opaque `state` payload - see `LogsSavedViewState`. */
	toSavedViewState(): LogsSavedViewState {
		return {
			timeRangePreset: this.filter.timeRangePreset,
			customRange: this.filter.customRange
				? { from: this.filter.customRange.from.toISOString(), to: this.filter.customRange.to.toISOString() }
				: null,
			services: [...this.filter.services],
			scopeNames: [...this.filter.scopeNames],
			traceSpan: { ...this.filter.traceSpan, services: [...this.filter.traceSpan.services] },
			severityNumbers: [...this.filter.severityNumbers],
			search: this.filter.search,
			searchAllFields: this.filter.searchAllFields,
			attributeFilters: this.filter.attributeFilters.map((a) => ({ ...a })),
			bodyJsonFilters: this.filter.bodyJsonFilters.map((f) => ({ ...f })),
			postProcessFunctions: this.filter.postProcessFunctions.map((f) => ({ ...f })),
			timeShiftSeconds: this.filter.timeShiftSeconds,
			maxLinesPerRow: this.filter.maxLinesPerRow,
			showTimestampColumn: this.filter.showTimestampColumn,
			showBodyColumn: this.filter.showBodyColumn,
			bodyColumns: [...this.filter.bodyColumns],
			volumeGroupBy: this.filter.volumeGroupBy ? { ...this.filter.volumeGroupBy } : null,
			bucketWidthSeconds: this.filter.bucketWidthSeconds
		};
	}

	/**
	 * Restores a saved view's filter (from saved-views-api's opaque `unknown` - defensively
	 * narrowed since the payload came back through a JsonElement, not a typed response) and
	 * re-runs the search. Always turns live tail off first - a saved view's whole point is a
	 * specific filter, not "go live" (same reasoning `TimeRangePicker` already disables
	 * custom ranges while live), then delegates to `applyFilterChange` so "how a filter
	 * change re-runs the query" stays defined in exactly one place.
	 */
	applySavedViewState(state: unknown): void {
		this.live = false;
		this.selectedBucketRange = null;
		this.filter = filterStateFromSavedView(state);
		this.patternFilterLabel = null;
		this.applyFilterChange();
	}

	/**
	 * One-shot filter applied when a row's "View occurrences" is clicked in PatternsModal
	 * - narrows the search to exactly the rows that produced one Drain cluster. Always
	 * turns live tail off first, same reasoning `applySavedViewState` already documents:
	 * the point is a specific filter, not "go live".
	 */
	applyPatternIdFilter(patternId: string, label: string): void {
		this.live = false;
		this.selectedBucketRange = null;
		this.filter.patternId = patternId;
		this.patternFilterLabel = label || patternId;
		this.applyFilterChange();
	}

	/**
	 * EventDetailSheet's "Logs for this trace" - drops every content filter and narrows to
	 * one trace id, keeping the time range (and display prefs) so the trace's lines are
	 * visible without clearing filters by hand. Live tail off, same as the other drill-downs.
	 */
	applyTraceIdFilter(traceId: string): void {
		this.live = false;
		this.#clearContentFilters();
		this.filter.traceId = traceId;
		this.applyFilterChange();
	}

	/** Clears the trace-id drill-down - the dismissible badge in LogsToolbar. */
	clearTraceIdFilter(): void {
		if (!this.filter.traceId) return;
		this.filter.traceId = '';
		this.applyFilterChange();
	}

	/**
	 * AttributeTable's "replace filters with this" - like `addAttributeValueFilter` but
	 * first drops every other content filter, so the explorer shows only this one
	 * attribute match within the current time range.
	 */
	replaceFiltersWithAttribute(bag: AttributeBag, key: string, value: string): void {
		this.live = false;
		this.#clearContentFilters();
		this.filter.attributeFilters = [{ bag, key, value, operator: 'Equals' }];
		this.applyFilterChange();
	}

	/** Clears a pattern-id drill-down applied via applyPatternIdFilter - shown as a dismissible badge in LogsToolbar. */
	clearPatternIdFilter(): void {
		if (!this.filter.patternId) return;
		this.filter.patternId = '';
		this.patternFilterLabel = null;
		this.applyFilterChange();
	}

	/**
	 * Arrival filter for the "View related logs" deep link from a Metrics chart (see
	 * MetricChart.svelte / `#lib/deep-links.ts`, and `+page.svelte`'s onMount, which is
	 * the only caller - parses the incoming `service`/`range`/`attrKey`/`attrValue` URL
	 * params and lands here). Same "specific filter, not live, wholesale filter
	 * reassignment" shape as `applySavedViewState`, and `attribute` is excluded from
	 * saved views for the same reason `patternId` is - this is a one-off hop, not
	 * something to persist and reproduce later.
	 */
	applyDeepLinkFilter(params: { services: string[]; timeRangePreset: TimeRangePreset; attribute: AttributeFilter | null }): void {
		this.live = false;
		this.selectedBucketRange = null;
		this.filter = {
			timeRangePreset: params.timeRangePreset,
			customRange: null,
			services: params.services,
			scopeNames: [],
			traceSpan: emptyTraceSpanFilter(),
			severityNumbers: [],
			search: '',
			searchAllFields: false,
			patternId: '',
			traceId: '',
			attribute: params.attribute,
			attributeFilters: [],
			bodyJsonFilters: [],
			postProcessFunctions: [],
			timeShiftSeconds: null,
			maxLinesPerRow: this.filter.maxLinesPerRow, // a display preference, not part of the deep link - keep whatever the user already chose
			showTimestampColumn: this.filter.showTimestampColumn, // same
			showBodyColumn: this.filter.showBodyColumn, // same
			bodyColumns: [...this.filter.bodyColumns], // same
			volumeGroupBy: null, // tied to whatever attributes were being looked at before - a fresh deep-link filter starts ungrouped
			bucketWidthSeconds: null // the deep link carries its own time range, so start from the auto-pick for it
		};
		this.patternFilterLabel = null;
		this.applyFilterChange();
	}

	/** Clears a deep-link attribute filter (the dismissible badge in LogsToolbar) - service/time-range are left alone, since those already have their own visible, editable controls. */
	clearAttributeFilter(): void {
		if (!this.filter.attribute) return;
		this.filter.attribute = null;
		this.applyFilterChange();
	}

	/**
	 * Opens the Logs "context" view for one anchor event - LogRow's row-menu "View
	 * context" action and openContextFromDeepLink both call this. Resets the
	 * before/after window back to CONTEXT_PAGE_SIZE each time (a fresh anchor means a
	 * fresh window, even if a previous context view had been expanded via "Load more").
	 */
	async openContext(event: { eventId: string; timestamp: string }): Promise<void> {
		this.#contextAbort?.abort();
		const abort = new AbortController();
		this.#contextAbort = abort;

		this.#contextBefore = CONTEXT_PAGE_SIZE;
		this.#contextAfter = CONTEXT_PAGE_SIZE;
		this.contextLoading = true;
		this.contextError = null;
		this.contextView = null;
		try {
			const res = await getLogContext(
				{ eventId: event.eventId, timestamp: event.timestamp, before: this.#contextBefore,
					after: this.#contextAfter,
					sameSource: this.contextSameSource
				},
				abort.signal
			);
			if (abort.signal.aborted) return;
			this.contextView = {
				anchorEventId: event.eventId,
				anchorTimestamp: event.timestamp,
				events: res.events,
				hasMoreBefore: res.hasMoreBefore,
				hasMoreAfter: res.hasMoreAfter,
				sourceKey: res.sourceKey,
				sourceValue: res.sourceValue
			};
		} catch (err) {
			if (abort.signal.aborted) return;
			this.contextError = err instanceof Error ? err.message : String(err);
		} finally {
			if (!abort.signal.aborted) this.contextLoading = false;
		}
	}

	/** Arrival hook for a `?context=`/`?ts=` permalink (see `#lib/deep-links.ts`) - +page.svelte's onMount is the only caller. */
	openContextFromDeepLink(params: { eventId: string; timestamp: string }): void {
		void this.openContext(params);
	}

	/** Flips the "same source" scope and re-fetches the window around the current anchor. */
	setContextSameSource(next: boolean): void {
		const view = this.contextView;
		if (!view || this.contextSameSource === next) return;
		this.contextSameSource = next;
		void this.openContext({ eventId: view.anchorEventId, timestamp: view.anchorTimestamp });
	}

	closeContext(): void {
		this.#contextAbort?.abort();
		this.contextSameSource = false;
		this.contextView = null;
		this.contextError = null;
		this.contextLoading = false;
		this.contextLoadingMore = null;
	}

	/**
	 * Grows the requested direction's window by CONTEXT_PAGE_SIZE (capped at CONTEXT_MAX)
	 * and re-fetches the whole context from the same anchor - simpler than paginating off
	 * the edge event's own cursor, and cheap enough at these sizes (a context view is
	 * capped at CONTEXT_MAX events per direction either way).
	 */
	async #loadMoreContext(direction: 'before' | 'after'): Promise<void> {
		const view = this.contextView;
		if (!view || this.contextLoadingMore) return;
		if (direction === 'before' ? !view.hasMoreBefore : !view.hasMoreAfter) return;

		this.contextLoadingMore = direction;
		if (direction === 'before') {
			this.#contextBefore = Math.min(this.#contextBefore + CONTEXT_PAGE_SIZE, CONTEXT_MAX);
		} else {
			this.#contextAfter = Math.min(this.#contextAfter + CONTEXT_PAGE_SIZE, CONTEXT_MAX);
		}

		try {
			const res = await getLogContext({
				eventId: view.anchorEventId,
				timestamp: view.anchorTimestamp,
				before: this.#contextBefore,
				after: this.#contextAfter,
				sameSource: this.contextSameSource
			});
			// A close() (or a fresh openContext) between the request and its response
			// would otherwise clobber the newer state with this stale one.
			if (this.contextView?.anchorEventId !== view.anchorEventId) return;
			this.contextView = {
				...view,
				events: res.events,
				hasMoreBefore: res.hasMoreBefore,
				hasMoreAfter: res.hasMoreAfter,
				sourceKey: res.sourceKey,
				sourceValue: res.sourceValue
			};
		} catch (err) {
			this.contextError = err instanceof Error ? err.message : String(err);
		} finally {
			this.contextLoadingMore = null;
		}
	}

	loadMoreContextBefore(): void {
		void this.#loadMoreContext('before');
	}

	loadMoreContextAfter(): void {
		void this.#loadMoreContext('after');
	}

	/** Wired to `document.visibilitychange` from the page - spares the server building up drops for a backgrounded tab. */
	handleVisibilityChange(hidden: boolean): void {
		if (!this.live || !this.#connection) return;
		if (hidden) this.#connection.pause();
		else this.#connection.resume();
	}

	dispose(): void {
		this.#searchAbort?.abort();
		this.#contextAbort?.abort();
		this.#connection?.close();
		this.#connection = null;
	}
}
