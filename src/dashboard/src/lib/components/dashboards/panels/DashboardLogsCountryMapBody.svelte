<script lang="ts">
	// A Logs panel drawn as a country map (ADR-0294). Unlike DashboardLogsPanelBody it needs no
	// LogsExplorerState: it builds the panel's effective filter the same way the "Open in Logs"
	// link does (`panelExplorerState` - saved query, then the dashboard's time range, then the
	// variables) and asks `/api/logs/attribute-values` for every value of the country attribute,
	// with `includeMissing` so logs without one are counted rather than dropped.
	import { untrack } from 'svelte';
	import { getLogAttributeValues } from '#lib/api.ts';
	import { Spinner } from '#lib/components/ui/spinner/index.ts';
	import { COUNTRY_VALUES_LIMIT, summarizeCountries, type CountrySummary } from '#lib/dashboards/country-map.ts';
	import { loadCountryOutlines, type CountryOutlines } from '#lib/dashboards/country-outlines.ts';
	import { panelExplorerState } from '#lib/dashboards/explore-links.ts';
	import type { ResolvedVariableOverrides } from '#lib/dashboards/variables.ts';
	import { buildLogFilter, filterStateFromSavedView } from '#lib/logs/state.svelte.ts';
	import { resolveTimeRange, type TimeRangePreset } from '#lib/logs/time-range.ts';
	import { withBase } from '#lib/paths.ts';
	import CountryMapVisualization from './visualizations/CountryMapVisualization.svelte';
	import * as m from '#lib/paraglide/messages.js';

	let {
		query,
		countryKey,
		timeRangeOverride,
		variableOverrides,
		refreshToken,
		onSelect
	}: {
		query: unknown;
		countryKey: string;
		timeRangeOverride: TimeRangePreset | null;
		variableOverrides: ResolvedVariableOverrides;
		refreshToken: number;
		onSelect: (value: string) => void;
	} = $props();

	let outlines = $state<CountryOutlines | null>(null);
	let summary = $state<CountrySummary | null>(null);
	let error = $state<string | null>(null);

	async function load(signal: AbortSignal): Promise<void> {
		const state = panelExplorerState({ panelType: 'Logs', query }, timeRangeOverride, variableOverrides);
		const f = filterStateFromSavedView(state);
		const filter = buildLogFilter(f, resolveTimeRange(f.timeRangePreset, f.customRange ?? undefined));
		try {
			const [shapes, response] = await Promise.all([
				loadCountryOutlines(),
				getLogAttributeValues({ filter, bag: 'Log', key: countryKey, limit: COUNTRY_VALUES_LIMIT, includeMissing: true }, signal)
			]);
			if (signal.aborted) return;
			outlines = shapes;
			summary = summarizeCountries(response.values, new Set(Object.keys(shapes.countries)));
			error = null;
		} catch (err) {
			if (signal.aborted) return;
			error = err instanceof Error ? err.message : String(err);
		}
	}

	// Re-runs on any input change and on each auto-refresh tick (`refreshToken`), cancelling a
	// request still in flight. The previous result stays on screen while the next one loads.
	$effect(() => {
		void [query, countryKey, timeRangeOverride, variableOverrides, refreshToken];
		const controller = new AbortController();
		untrack(() => void load(controller.signal));
		return () => controller.abort();
	});

	const pipelineRulesHref = withBase('/settings/pipeline-rules');
</script>

{#if error && !summary}
	<p class="text-destructive p-3 text-sm">{error}</p>
{:else if !summary || !outlines}
	<div class="flex flex-1 items-center justify-center py-8"><Spinner /></div>
{:else if summary.total === 0}
	<p class="text-muted-foreground flex flex-1 items-center justify-center p-3 text-sm">{m.countryMap_emptyNoLogs()}</p>
{:else if summary.total === summary.missing}
	<div class="text-muted-foreground flex flex-1 flex-col items-center justify-center gap-1 p-3 text-center text-sm">
		<p>{m.countryMap_emptyNoAttribute({ key: countryKey })}</p>
		<p>
			{m.countryMap_emptyNoAttributeHint()}
			<a class="text-foreground underline underline-offset-2" href={pipelineRulesHref}>{m.countryMap_pipelineRulesLink()}</a>
		</p>
	</div>
{:else}
	<CountryMapVisualization {summary} {outlines} {countryKey} {onSelect} />
{/if}
