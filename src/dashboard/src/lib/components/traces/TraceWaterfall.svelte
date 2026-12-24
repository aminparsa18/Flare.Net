<script lang="ts">
	// The one genuinely new visualization in this roadmap slice - no existing component
	// in this dashboard renders a parent-child timeline. Hand-rolled with plain
	// absolutely-positioned divs (not SVG, not @xyflow/svelte - the latter is in
	// package.json but unused anywhere in this app and isn't a good fit for a strictly
	// time-axis layout), the same "hand-roll it, no charting library" precedent
	// VolumeChart.svelte already set for this dashboard.
	import type { SpanDto, SpanEventDto } from '#lib/traces-api.ts';
	import { formatDurationNano } from '#lib/traces/duration.ts';
	import { traceDetailContext } from '#lib/traces/trace-context.ts';
	import { computeCriticalPath } from '#lib/traces/critical-path.ts';
	import { detectNPlusOne } from '#lib/traces/n-plus-one.ts';
	import { spanProfileHref } from '#lib/profiles/span-link.ts';
	import { formatNumber } from '#lib/format/number.ts';
	import FlameIcon from '@lucide/svelte/icons/flame';
	import DatabaseZapIcon from '@lucide/svelte/icons/database-zap';
	import type { SpanTreeRow } from '#lib/traces/span-tree.ts';
	import { kindIcon, kindLabel } from '#lib/traces/status.ts';
	import TraceColorLegend from './TraceColorLegend.svelte';
	import ZapIcon from '@lucide/svelte/icons/zap';
	import TimerIcon from '@lucide/svelte/icons/timer';
	import * as Tooltip from '#lib/components/ui/tooltip/index.ts';
	import { Spinner } from '#lib/components/ui/spinner/index.ts';
	import ChevronRightIcon from '@lucide/svelte/icons/chevron-right';
	import ChevronsDownUpIcon from '@lucide/svelte/icons/chevrons-down-up';
	import ChevronsUpDownIcon from '@lucide/svelte/icons/chevrons-up-down';
	import * as m from '#lib/paraglide/messages.js';
	import { onMount, tick, untrack } from 'svelte';
	import { SvelteSet } from 'svelte/reactivity';
	import { formatTimeOfDay } from '#lib/time/format.ts';

	const detail = traceDetailContext.get();

	// One DOM node per rendered row, keyed by spanId - populated/cleared by the
	// `registerRow` action below. Only way to scroll a specific row into view from the
	// Slowest Spans panel; SvelteKit has no built-in "give me this list item's element"
	// primitive for a plain (non-virtualized) `{#each}`.
	const rowEls = new Map<string, HTMLElement>();
	function registerRow(node: HTMLElement, spanId: string) {
		rowEls.set(spanId, node);
		return {
			destroy() {
				rowEls.delete(spanId);
			}
		};
	}

	// Span ids whose subtrees are hidden. Per-view UI state only - not persisted, not in
	// the URL.
	const collapsed = new SvelteSet<string>();

	// A target may sit inside a collapsed subtree - expand its ancestors so it actually
	// has a row to scroll to.
	function expandAncestors(spanIds: Iterable<string>) {
		const parentOf = new Map((detail.trace?.spans ?? []).map((s) => [s.spanId, s.parentSpanId]));
		const seen = new Set<string>();
		for (const spanId of spanIds) {
			for (let p = parentOf.get(spanId); p && !seen.has(p); p = parentOf.get(p)) {
				seen.add(p);
				collapsed.delete(p);
			}
		}
	}

	async function scrollToSpan(spanId: string, behavior: ScrollBehavior = 'smooth') {
		expandAncestors([spanId]);
		await tick();
		rowEls.get(spanId)?.scrollIntoView({ block: 'center', behavior });
	}

	function jumpToSpan(spanId: string, behavior: ScrollBehavior = 'smooth') {
		detail.selectedSpanId = spanId;
		return scrollToSpan(spanId, behavior);
	}

	// Span search: every match gets a visible row (ancestors of collapsed matches are
	// expanded once per query), and the current match scrolls into view as the user
	// steps through them.
	$effect(() => {
		const matches = detail.spanSearchMatches;
		untrack(() => expandAncestors(matches));
	});
	$effect(() => {
		const id = detail.focusedMatchId;
		if (id) untrack(() => void scrollToSpan(id));
	});

	// A `?span=` deep link (see TraceDetailState.load) - or a span still selected when
	// switching back from the Service Map tab - lands already scrolled to that row
	// rather than at the top of the waterfall.
	onMount(() => {
		if (detail.selectedSpanId) void jumpToSpan(detail.selectedSpanId, 'instant');
	});

	function toggleCollapsed(spanId: string) {
		if (collapsed.has(spanId)) collapsed.delete(spanId);
		else collapsed.add(spanId);
	}

	function collapseAll() {
		for (const row of tree) if (row.descendants > 0) collapsed.add(row.span.spanId);
	}

	// Same pre-order list the span search steps through - see #lib/traces/span-tree.ts.
	const tree = $derived(detail.spanTree);

	const hasNesting = $derived(tree.some((row) => row.descendants > 0));

	// `tree` is in pre-order, so a collapsed row's subtree is exactly the next
	// `descendants` entries - skip past them.
	const rows = $derived.by((): SpanTreeRow[] => {
		if (collapsed.size === 0) return tree;
		const result: SpanTreeRow[] = [];
		for (let i = 0; i < tree.length; i++) {
			const row = tree[i];
			result.push(row);
			if (collapsed.has(row.span.spanId)) i += row.descendants;
		}
		return result;
	});

	const nPlusOne = $derived(detectNPlusOne(detail.trace?.spans ?? []));

	const criticalPath = $derived(computeCriticalPath(detail.trace?.spans ?? []));
	const criticalSpanIds = $derived(new Set(criticalPath?.contributionMs.keys() ?? []));
	// Floored at 1ms, same reasoning as `totalMs` below - avoids a divide-by-zero for
	// the percentage callout on a (degenerate) zero-duration root span.
	const rootDurationMs = $derived(
		criticalPath ? Math.max(1, new Date(criticalPath.root.endTime).getTime() - new Date(criticalPath.root.startTime).getTime()) : 1
	);

	const traceStartMs = $derived(Math.min(...(detail.trace?.spans.map((s) => new Date(s.startTime).getTime()) ?? [0])));
	const traceEndMs = $derived(Math.max(...(detail.trace?.spans.map((s) => new Date(s.endTime).getTime()) ?? [0])));
	// Floored at 1ms so a trace with a single zero-duration span doesn't divide by zero.
	const totalMs = $derived(Math.max(1, traceEndMs - traceStartMs));

	const ticks = $derived([0, 0.25, 0.5, 0.75, 1].map((fraction) => fraction * totalMs));

	// Top N by their own duration - not the critical path's "what determined the trace's
	// end time" (a slow span racing a slower sibling never shows up there), a distinct
	// and simpler question: "what took the longest, period." Only worth showing once
	// there's more than one span to rank.
	const SLOWEST_SPANS_SHOWN = 5;
	const slowestSpans = $derived.by((): SpanDto[] => {
		const spans = detail.trace?.spans ?? [];
		return [...spans].sort((a, b) => b.durationNano - a.durationNano).slice(0, SLOWEST_SPANS_SHOWN);
	});
	// Floored at 1 so a slowest-of-zero-duration-spans trace doesn't divide by zero.
	const slowestMaxDurationNano = $derived(Math.max(slowestSpans[0]?.durationNano ?? 1, 1));

	function startOffsetMs(span: SpanDto): number {
		return new Date(span.startTime).getTime() - traceStartMs;
	}

	// Absolute wall-clock start for the hover popover - ms precision, the finest a JS Date
	// carries (the span's own nanosecond startTime string is truncated here, but the
	// offset/duration lines above it are what carry sub-ms detail anyway).
	function formatStartTime(iso: string): string {
		return formatTimeOfDay(iso, 'ms');
	}

	function barStyle(span: SpanDto): string {
		const durationMs = Math.max(new Date(span.endTime).getTime() - new Date(span.startTime).getTime(), 0);
		const leftPct = (startOffsetMs(span) / totalMs) * 100;
		// Minimum visible width so a near-zero-duration span (common for cheap internal
		// operations) still renders a clickable/visible sliver instead of vanishing.
		const widthPct = Math.max((durationMs / totalMs) * 100, 0.5);
		return `left: ${leftPct}%; width: ${widthPct}%;`;
	}

	// Event markers are positioned on the trace-wide axis (same as the bars), clamped to
	// it - an SDK can stamp an event slightly outside its span's own [start, end], and a
	// dot drawn past the edge of the cell would just be clipped away.
	function eventOffsetMs(event: SpanEventDto): number {
		return new Date(event.timestamp).getTime() - traceStartMs;
	}

	function eventLeftPct(event: SpanEventDto): number {
		return Math.min(Math.max((eventOffsetMs(event) / totalMs) * 100, 0), 100);
	}

	// OTel semantic conventions: exceptions are recorded as a span event named
	// "exception" carrying exception.type/message/stacktrace attributes.
	function isExceptionEvent(event: SpanEventDto): boolean {
		return event.name === 'exception';
	}

	// A hover preview, not the full attribute table (that's SpanDetailSheet's job) - an
	// exception shows its type + message; anything else its first few attributes. The
	// stack trace is never readable at tooltip size, so it's always left out.
	const EVENT_PREVIEW_ATTRIBUTES = 3;
	function eventPreviewAttributes(event: SpanEventDto): [string, string][] {
		const entries = Object.entries(event.attributes).filter(([key]) => key !== 'exception.stacktrace');
		if (isExceptionEvent(event)) {
			const preferred = entries.filter(([key]) => key === 'exception.type' || key === 'exception.message');
			if (preferred.length > 0) return preferred;
		}
		return entries.slice(0, EVENT_PREVIEW_ATTRIBUTES);
	}

	/** Stable semconv key first, then the pre-1.21 one; non-numeric values are ignored. */
	function httpStatus(attrs: Record<string, string>): number | null {
		const raw = attrs['http.response.status_code'] ?? attrs['http.status_code'];
		const code = raw ? Number(raw) : NaN;
		return Number.isInteger(code) && code >= 100 && code <= 599 ? code : null;
	}

	function httpStatusClass(code: number): string {
		if (code >= 500) return 'bg-destructive/15 text-destructive';
		if (code >= 400) return 'bg-warning/15 text-warning';
		if (code >= 300) return 'bg-muted text-muted-foreground';
		return 'bg-primary/15 text-primary';
	}

	function barColorClass(statusCode: string): string {
		switch (statusCode) {
			case 'STATUS_CODE_ERROR':
				return 'bg-destructive';
			case 'STATUS_CODE_OK':
				return 'bg-primary';
			default:
				return 'bg-muted-foreground/50';
		}
	}
</script>

<div class="flex min-h-0 flex-1 flex-col">
	<!-- Fixed, not part of the scrolling waterfall below - it's a fixed-size top-N
	     ranking, not something that grows with the trace, so there's no reason for it to
	     scroll away while the reader is digging through a long span list. -->
	{#if slowestSpans.length > 1}
		<div class="shrink-0 border-b px-3 py-2">
			<div class="text-muted-foreground mb-1.5 flex items-center gap-1.5 text-xs font-medium">
				<TimerIcon class="size-3.5" />
				{m.traceWaterfall_slowestSpansHeading()}
			</div>
			<div class="flex flex-col gap-0.5">
				{#each slowestSpans as span, i (span.spanId)}
					{@const KindIcon = kindIcon(span)}
					<button
						type="button"
						class="hover:bg-muted/50 flex w-full items-center gap-2 rounded px-1 py-0.5 text-left text-xs"
						onclick={() => jumpToSpan(span.spanId)}
					>
						<span class="text-muted-foreground w-4 shrink-0 text-right tabular-nums">{i + 1}.</span>
						<KindIcon class="text-muted-foreground size-3.5 shrink-0" title={kindLabel(span.kind)} />
						<span class="w-40 shrink-0 truncate" title={span.name}>{span.name || '—'}</span>
						<span class="text-muted-foreground w-16 shrink-0 text-right font-mono tabular-nums">
							{formatDurationNano(span.durationNano)}
						</span>
						<div class="h-3 min-w-0 flex-1">
							<div
								class="{barColorClass(span.statusCode)} h-full rounded-sm opacity-80"
								style="width: {Math.max((span.durationNano / slowestMaxDurationNano) * 100, 2)}%;"
							></div>
						</div>
					</button>
				{/each}
			</div>
		</div>
	{/if}

	<div class="flex min-h-0 flex-1 flex-col overflow-auto">
		<!-- Two-column grid (label | timeline), shared across the axis row and every span
		     row via the same CSS custom property trick TraceList/LogTable already use, so
		     the axis's tick marks stay pixel-aligned with every bar beneath them. -->
		<div class="flex min-h-0 flex-1 flex-col" style:--waterfall-label-width="280px">
			<!-- Callout + axis header stick together as one unit (rather than each being
			     independently `sticky top-0`, which would make the second one overlap the
			     first once both are pinned) - same trick as `--waterfall-label-width`, just
			     for stacking order instead of column alignment. -->
			<div class="sticky top-0 z-10 flex shrink-0 flex-col">
				<div class="bg-background border-b px-3 py-1.5 text-xs">
					<TraceColorLegend />
				</div>
				<!-- Critical-path callout: which spans actually determined when this trace
				     finished, as opposed to work that ran concurrently and simply lost the
				     race. Only worth a row when there's more than one span to distinguish - a
				     single-span trace is trivially "100% critical path" and saying so is noise. -->
				{#if criticalPath && criticalPath.topContributor && (detail.trace?.spans.length ?? 0) > 1}
					<div class="bg-warning/10 text-warning flex items-center gap-1.5 border-b px-3 py-1.5 text-xs">
						<ZapIcon class="size-3.5 shrink-0" />
						<span class="font-medium">{m.traceWaterfall_criticalPathLabel()}</span>
						<span class="text-warning/70">·</span>
						<span>{m.traceWaterfall_criticalPathCount({ count: criticalSpanIds.size, total: detail.trace?.spans.length ?? 0 })}</span>
						<span class="text-warning/70">·</span>
						<span>
							<span class="font-medium">{criticalPath.topContributor.span.name || '—'}</span>
							{' '}{m.traceWaterfall_criticalPathContribution({
								percent: Math.round((criticalPath.topContributor.ms / rootDurationMs) * 100),
								duration: formatDurationNano(criticalPath.topContributor.ms * 1_000_000)
							})}
						</span>
					</div>
				{/if}
				<div
					class="bg-muted/30 text-muted-foreground grid items-center border-b text-xs font-medium"
					style="grid-template-columns: var(--waterfall-label-width) 1fr; height: 28px;"
				>
					<span class="flex items-center gap-1 px-3">
						<span class="flex-1">{m.traceWaterfall_spanColumnHeader()}</span>
						{#if hasNesting}
							<button
								type="button"
								class="hover:bg-muted hover:text-foreground rounded p-0.5"
								title={m.traceWaterfall_expandAll()}
								aria-label={m.traceWaterfall_expandAll()}
								onclick={() => collapsed.clear()}
							>
								<ChevronsUpDownIcon class="size-3.5" />
							</button>
							<button
								type="button"
								class="hover:bg-muted hover:text-foreground rounded p-0.5"
								title={m.traceWaterfall_collapseAll()}
								aria-label={m.traceWaterfall_collapseAll()}
								onclick={collapseAll}
							>
								<ChevronsDownUpIcon class="size-3.5" />
							</button>
						{/if}
					</span>
					<!-- pr-3 + the last tick's own -translate-x-full keep the "total duration" label
					     flush with, not overflowing past, the container's right edge - a left-anchored
					     0% tick needs no such adjustment, so only the last one gets it. -->
					<div class="relative h-full pr-3">
						{#each ticks as tick, i (tick)}
							<span
								class="absolute top-1/2 -translate-y-1/2 {i === ticks.length - 1 ? '-translate-x-full' : ''}"
								style="left: {(tick / totalMs) * 100}%;"
							>
								{formatDurationNano(tick * 1_000_000)}
							</span>
						{/each}
					</div>
				</div>
			</div>

			<Tooltip.Provider delayDuration={300}>
			{#each rows as { span, depth, descendants } (span.spanId)}
				{@const KindIcon = kindIcon(span)}
				{@const isCollapsed = collapsed.has(span.spanId)}
				{@const isMatch = detail.spanSearchMatchSet.has(span.spanId)}
				{@const finding = nPlusOne.get(span.spanId)}
				{@const profile = detail.profiles.get(span.spanId)}
				<!-- role="button" div rather than a real <button>: the row nests the
				     expand/collapse toggle, and a <button> can't contain another. Explicit
				     aria-label so the row's accessible name isn't prefixed with the nested
				     toggle's "Collapse children". -->
				<div
					role="button"
					tabindex="0"
					aria-label="{span.name || '—'} · {span.serviceName || '—'}"
					class="hover:bg-muted/50 focus-visible:bg-muted/50 grid w-full cursor-pointer items-center border-b text-left focus-visible:outline-none
						{detail.selectedSpanId === span.spanId ? 'bg-muted' : isMatch ? 'bg-primary/10' : ''}
						{detail.spanSearchActive && !isMatch ? 'opacity-40' : ''}
						{detail.focusedMatchId === span.spanId ? 'ring-primary ring-2 ring-inset' : ''}"
					style="grid-template-columns: var(--waterfall-label-width) 1fr; height: 32px;"
					onclick={() => (detail.selectedSpanId = span.spanId)}
					onkeydown={(e) => {
						if (e.target !== e.currentTarget || (e.key !== 'Enter' && e.key !== ' ')) return;
						e.preventDefault();
						detail.selectedSpanId = span.spanId;
					}}
					use:registerRow={span.spanId}
				>
					<!-- min-w-0 on the flex row + flex-1/min-w-0 on the name span is required for the
					     name to actually shrink-to-ellipsis instead of being crowded out entirely -
					     flex items default to min-width:auto, so without this a long serviceName
					     (real OTel SDK default is "unknown_service:<process name>", easily 30+
					     chars) pushed the name span's rendered width to ~0. The service name gets a
					     capped max-width instead of shrink-0 so it truncates too rather than
					     dominating the row. -->
					<span class="flex min-w-0 items-center gap-1 px-3 text-sm" style="padding-left: {8 + depth * 16}px;">
						<!-- Fixed-width slot on every row (empty for leaves) so names stay aligned
						     at the same depth whether or not a sibling has children. -->
						{#if descendants > 0}
							<button
								type="button"
								class="text-muted-foreground hover:bg-muted hover:text-foreground -my-1 flex size-4 shrink-0 items-center justify-center rounded"
								aria-expanded={!isCollapsed}
								aria-label={isCollapsed ? m.traceWaterfall_expandSpan() : m.traceWaterfall_collapseSpan()}
								onclick={(e) => {
									e.stopPropagation();
									toggleCollapsed(span.spanId);
								}}
							>
								<ChevronRightIcon class="size-3.5 transition-transform {isCollapsed ? '' : 'rotate-90'}" />
							</button>
						{:else if detail.partialSpanIds.has(span.spanId)}
							<!-- Large trace loaded lazily by depth: this span has children not fetched yet. -->
							<button
								type="button"
								class="text-muted-foreground hover:bg-muted hover:text-foreground -my-1 flex size-4 shrink-0 items-center justify-center rounded"
								aria-label={m.traceWaterfall_loadChildren()}
								title={m.traceWaterfall_loadChildren()}
								disabled={detail.loadingChildIds.has(span.spanId)}
								onclick={(e) => {
									e.stopPropagation();
									void detail.loadChildren(span.spanId);
								}}
							>
								{#if detail.loadingChildIds.has(span.spanId)}
									<Spinner class="size-3" />
								{:else}
									<ChevronRightIcon class="size-3.5" />
								{/if}
							</button>
						{:else}
							<span class="size-4 shrink-0"></span>
						{/if}
						<KindIcon class="text-muted-foreground size-3.5 shrink-0" title={kindLabel(span.kind)} />
						{#if criticalSpanIds.has(span.spanId)}
							<ZapIcon class="text-warning size-3 shrink-0" />
						{/if}
						<span class="min-w-0 flex-1 truncate">{span.name || '—'}</span>
						{#if profile}
							{@const label = m.traceWaterfall_viewProfile({ count: formatNumber(profile.sampleCount) })}
							<a
								class="text-muted-foreground hover:bg-muted hover:text-foreground -my-1 flex size-5 shrink-0 items-center justify-center rounded"
								href={spanProfileHref(span.traceId, profile)}
								title={label}
								aria-label={label}
								onclick={(e) => e.stopPropagation()}
							>
								<FlameIcon class="size-3.5" />
							</a>
						{/if}
						{#if finding}
							{@const label = m.traceWaterfall_nPlusOne({ count: finding.count, statement: finding.statement })}
							<span
								class="bg-warning/15 text-warning flex max-w-[45%] shrink-0 items-center gap-1 rounded px-1 text-xs"
								title={label}
							>
								<DatabaseZapIcon class="size-3 shrink-0" />
								<span class="truncate">{label}</span>
							</span>
						{/if}
						{#if isCollapsed}
							<span
								class="bg-muted text-muted-foreground shrink-0 rounded px-1 text-xs tabular-nums"
								title={m.traceWaterfall_hiddenSpans({ count: descendants })}
							>
								+{descendants}
							</span>
						{/if}
						<span class="text-muted-foreground max-w-[40%] shrink truncate text-xs">· {span.serviceName || '—'}</span>
					</span>
					<!-- Hover popover (signoz#4241): duration/start without opening the span
					     detail sheet. The whole timeline cell is the hover target, not just the
					     bar - a near-zero-duration span's bar is a 2px sliver nobody can hit - but
					     the popover anchors to the bar itself (customAnchor) so it still points at
					     the span it describes. Attribute selector, not an id: spanIds are hex and
					     can start with a digit, which a CSS `#id` selector can't. -->
					<div class="relative h-5">
					<Tooltip.Root>
						<Tooltip.Trigger>
							{#snippet child({ props })}
								<div {...props} class="relative h-full">
									<!-- Critical-path spans render at full color/opacity; everything else fades
									     back so the handful of spans that actually determined the trace's end
									     time stand out from the ones that just ran alongside them (see
									     #lib/traces/critical-path.ts). -->
									<div
										data-waterfall-bar={span.spanId}
										class="{detail.colorOf(span) ? '' : 'bg-muted-foreground/50'} absolute top-0 h-full min-w-[2px] rounded-sm {criticalSpanIds.has(
											span.spanId
										)
											? 'ring-warning opacity-100 ring-2'
											: span.statusCode === 'STATUS_CODE_ERROR'
												? 'opacity-80'
												: 'opacity-40'} {span.statusCode === 'STATUS_CODE_ERROR'
											? 'shadow-[inset_0_0_0_4px_var(--destructive)]'
											: ''}"
										style="{barStyle(span)} {detail.colorOf(span) ? `background: ${detail.colorOf(span)};` : ''}"
									></div>
								</div>
							{/snippet}
						</Tooltip.Trigger>
						<Tooltip.Content customAnchor={`[data-waterfall-bar="${span.spanId}"]`}>
							<div class="flex flex-col gap-0.5">
								<span class="font-medium">{span.name || '—'}</span>
								<span class="opacity-70">{span.serviceName || '—'}</span>
								<span>{m.traceWaterfall_hoverDuration({ duration: formatDurationNano(span.durationNano) })}</span>
								<span>{m.traceWaterfall_hoverOffset({ offset: formatDurationNano(startOffsetMs(span) * 1_000_000) })}</span>
								<span class="opacity-70 tabular-nums">{formatStartTime(span.startTime)}</span>
								{#if span.events.length > 0}
									<span>{m.traceWaterfall_hoverEventCount({ count: span.events.length })}</span>
								{/if}
							</div>
						</Tooltip.Content>
					</Tooltip.Root>
					<!-- Span event markers (signoz#7889): one dot per event at its timestamp, on
					     top of the bar. A sibling overlay rather than children of the bar's
					     tooltip trigger, so hovering a dot swaps the span popover for the
					     event's own instead of nesting two tooltips. The layer ignores the
					     pointer so the span hover target underneath still works everywhere
					     except the dots themselves; a click on a dot bubbles to the row and
					     selects the span, whose detail sheet lists the full event. -->
					<!-- Exception dots get a bigger, thicker ring: on an error span the bar is
					     already bg-destructive, so a red dot is visible only by its ring. -->
					{#if span.events.length > 0}
						<div class="pointer-events-none absolute inset-0">
							{#each span.events as event, i (i)}
								{@const isException = isExceptionEvent(event)}
								<Tooltip.Root>
									<Tooltip.Trigger>
										{#snippet child({ props })}
											<span
												{...props}
												class="{isException
													? 'bg-destructive size-2.5 ring-2'
													: 'bg-foreground size-2 ring-1'} ring-background pointer-events-auto absolute top-1/2 -translate-x-1/2 -translate-y-1/2 rounded-full"
												style="left: {eventLeftPct(event)}%;"
												aria-label={event.name || '—'}
											></span>
										{/snippet}
									</Tooltip.Trigger>
									<Tooltip.Content>
										<div class="flex max-w-80 flex-col gap-0.5">
											<span class="font-medium">{event.name || '—'}</span>
											<span>{m.traceWaterfall_hoverEventOffset({ offset: formatDurationNano(eventOffsetMs(event) * 1_000_000) })}</span>
											<span class="opacity-70 tabular-nums">{formatStartTime(event.timestamp)}</span>
											{#each eventPreviewAttributes(event) as [key, value] (key)}
												<span class="line-clamp-2 break-words"><span class="opacity-70">{key}:</span> {value}</span>
											{/each}
										</div>
									</Tooltip.Content>
								</Tooltip.Root>
							{/each}
						</div>
					{/if}
					</div>
				</div>
			{/each}
			</Tooltip.Provider>
		</div>
	</div>
</div>
