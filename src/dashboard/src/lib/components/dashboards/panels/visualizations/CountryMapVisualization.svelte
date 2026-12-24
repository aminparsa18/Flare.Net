<script lang="ts">
	// The Logs panel's country map (ADR-0294): each country shaded by how many logs carry its
	// code, in log-spaced classes (`classBreaks`) of the `--map-1..5` ramp. Color is never the
	// only cue: hovering names the country and count, the legend gives each class's range, and
	// the Table view lists every value - including logs with no country and codes that aren't
	// on the map - as rows a keyboard can reach. The paths themselves aren't focusable (235 tab
	// stops would bury the panel), so the table is the keyboard route to "open these logs".
	import { COUNTRY_VALUES_LIMIT, classBreaks, classColorVar, classIndex, classRanges, regionName, type CountryRow, type CountrySummary } from '#lib/dashboards/country-map.ts';
	import type { CountryOutlines } from '#lib/dashboards/country-outlines.ts';
	import { getLocale } from '#lib/paraglide/runtime.js';
	import * as m from '#lib/paraglide/messages.js';

	let {
		summary,
		outlines,
		countryKey,
		onSelect
	}: {
		summary: CountrySummary;
		outlines: CountryOutlines;
		countryKey: string;
		/** A country (or table row) was clicked - `value` as stored, `''` for "no country". */
		onSelect: (value: string) => void;
	} = $props();

	let view = $state<'map' | 'table'>('map');

	const locale = $derived(getLocale());
	const numberFormat = $derived(new Intl.NumberFormat(locale));
	const breaks = $derived(classBreaks(summary.peak));
	const ranges = $derived(classRanges(breaks));
	const codes = $derived(Object.keys(outlines.countries));

	function fillFor(code: string): string {
		const count = summary.byCode.get(code) ?? 0;
		const index = classIndex(count, breaks);
		return index < 0 ? 'var(--map-empty)' : `var(${classColorVar(index, breaks.length)})`;
	}

	function nameFor(code: string): string {
		return regionName(code, locale) ?? code;
	}

	function rowLabel(row: CountryRow): string {
		switch (row.kind) {
			case 'missing':
				return m.countryMap_noCountry();
			case 'unknown':
				return m.countryMap_unknownValue({ value: row.value });
			default:
				return `${nameFor(row.value)} (${row.value})`;
		}
	}

	function share(count: number): string {
		return summary.total > 0 ? `${((count / summary.total) * 100).toFixed(count / summary.total < 0.001 ? 2 : 1)}%` : '';
	}

	let hover = $state<{ code: string; x: number; y: number } | null>(null);
	let container = $state<HTMLDivElement>();

	function handlePointerMove(e: PointerEvent): void {
		const code = (e.target as Element).getAttribute?.('data-code');
		if (!code || !container) {
			hover = null;
			return;
		}
		const rect = container.getBoundingClientRect();
		hover = { code, x: e.clientX - rect.left, y: e.clientY - rect.top };
	}

	function handleClick(e: MouseEvent): void {
		const code = (e.target as Element).getAttribute?.('data-code');
		if (code && (summary.byCode.get(code) ?? 0) > 0) onSelect(code);
	}

	const hoverCount = $derived(hover ? (summary.byCode.get(hover.code) ?? 0) : 0);
	/** Keeps the tooltip inside the panel: flips left of the pointer past the middle. */
	const tooltipStyle = $derived.by(() => {
		if (!hover || !container) return '';
		const flip = hover.x > container.clientWidth / 2;
		return `top: ${hover.y + 12}px; ${flip ? `right: ${container.clientWidth - hover.x + 12}px` : `left: ${hover.x + 12}px`}`;
	});

	const notes = $derived(
		[
			summary.missing > 0 ? m.countryMap_noteMissing({ count: numberFormat.format(summary.missing) }) : null,
			summary.unmapped > 0 ? m.countryMap_noteUnmapped({ count: numberFormat.format(summary.unmapped) }) : null,
			summary.unknown > 0 ? m.countryMap_noteUnknown({ count: numberFormat.format(summary.unknown) }) : null,
			summary.truncated ? m.countryMap_noteTruncated({ limit: COUNTRY_VALUES_LIMIT }) : null
		].filter((n) => n !== null)
	);
</script>

<div class="flex min-h-0 flex-1 flex-col gap-1 p-2">
	{#if view === 'map'}
		<!-- svelte-ignore a11y_click_events_have_key_events, a11y_no_static_element_interactions -->
		<div bind:this={container} class="relative flex min-h-0 flex-1 items-center justify-center" onpointermove={handlePointerMove} onpointerleave={() => (hover = null)} onclick={handleClick}>
			<svg
				viewBox="0 0 {outlines.width} {outlines.height}"
				preserveAspectRatio="xMidYMid meet"
				class="h-full max-h-full w-full"
				role="img"
				aria-label={m.countryMap_ariaLabel({ key: countryKey, countries: summary.byCode.size })}
			>
				{#each codes as code (code)}
					<path
						d={outlines.countries[code]}
						data-code={code}
						fill={fillFor(code)}
						stroke="var(--card)"
						stroke-width="0.5"
						vector-effect="non-scaling-stroke"
						class={(summary.byCode.get(code) ?? 0) > 0 ? 'cursor-pointer' : ''}
					/>
				{/each}
				{#if hover}
					<!-- Drawn again on top so the whole outline shows, not just the edges no neighbor covers. -->
					<path d={outlines.countries[hover.code]} fill="none" stroke="var(--foreground)" stroke-width="1.5" vector-effect="non-scaling-stroke" pointer-events="none" />
				{/if}
			</svg>
			{#if hover}
				<div role="tooltip" class="bg-popover text-popover-foreground pointer-events-none absolute z-10 rounded-md border px-2 py-1 text-xs shadow-md" style={tooltipStyle}>
					<div class="font-medium">{nameFor(hover.code)} <span class="text-muted-foreground font-mono">{hover.code}</span></div>
					<div>{hoverCount > 0 ? m.countryMap_logs({ count: numberFormat.format(hoverCount), share: share(hoverCount) }) : m.countryMap_noLogs()}</div>
				</div>
			{/if}
		</div>
		<div class="text-muted-foreground flex flex-wrap items-center gap-x-3 gap-y-1 pr-3 text-[11px]">
			<ul class="flex flex-wrap items-center gap-x-2 gap-y-1" aria-label={m.countryMap_legend()}>
				{#each ranges as range, i (i)}
					<li class="flex items-center gap-1">
						<span class="inline-block size-2.5 rounded-sm" style="background: var({classColorVar(i, breaks.length)})"></span>
						<span class="tabular-nums">{range.from === range.to ? numberFormat.format(range.to) : `${numberFormat.format(range.from)}–${numberFormat.format(range.to)}`}</span>
					</li>
				{/each}
				<li class="flex items-center gap-1">
					<span class="inline-block size-2.5 rounded-sm border" style="background: var(--map-empty)"></span>
					<span>{m.countryMap_legendNone()}</span>
				</li>
			</ul>
			{#each notes as note (note)}
				<span>{note}</span>
			{/each}
			<button type="button" class="hover:text-foreground ml-auto underline-offset-2 hover:underline" onclick={() => (view = 'table')}>{m.countryMap_showTable()}</button>
		</div>
	{:else}
		<div class="min-h-0 flex-1 overflow-auto">
			<table class="w-full text-xs">
				<caption class="sr-only">{m.countryMap_tableCaption({ key: countryKey })}</caption>
				<thead class="bg-card text-muted-foreground sticky top-0 text-left">
					<tr>
						<th scope="col" class="py-1 pr-2 font-medium">{m.countryMap_columnCountry()}</th>
						<th scope="col" class="py-1 pr-2 text-right font-medium">{m.countryMap_columnLogs()}</th>
						<th scope="col" class="py-1 text-right font-medium">{m.countryMap_columnShare()}</th>
					</tr>
				</thead>
				<tbody>
					{#each summary.rows as row (row.value)}
						<tr class="border-t">
							<td class="py-1 pr-2">
								<button type="button" class="text-left underline-offset-2 hover:underline" onclick={() => onSelect(row.value)}>{rowLabel(row)}</button>
								{#if row.kind === 'unmapped'}<span class="text-muted-foreground"> · {m.countryMap_notOnMap()}</span>{/if}
							</td>
							<td class="py-1 pr-2 text-right tabular-nums">{numberFormat.format(row.count)}</td>
							<td class="text-muted-foreground py-1 text-right tabular-nums">{share(row.count)}</td>
						</tr>
					{/each}
				</tbody>
			</table>
		</div>
		<div class="text-muted-foreground flex pr-3 text-[11px]">
			{#if summary.truncated}<span>{m.countryMap_noteTruncated({ limit: COUNTRY_VALUES_LIMIT })}</span>{/if}
			<button type="button" class="hover:text-foreground ml-auto underline-offset-2 hover:underline" onclick={() => (view = 'map')}>{m.countryMap_showMap()}</button>
		</div>
	{/if}
</div>
