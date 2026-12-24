<script lang="ts">
	// A Logs panel's "Visualization" popover (ADR-0294): the volume chart every Logs panel had
	// before, or the country map, plus the attribute the map reads country codes from. Same
	// icon-triggered mini-form shape as DecimalsPopover.svelte; only rendered by
	// DashboardPanelCard.svelte for Logs panels while `editing`.
	import * as Popover from '#lib/components/ui/popover/index.ts';
	import { Button } from '#lib/components/ui/button/index.ts';
	import { Input } from '#lib/components/ui/input/index.ts';
	import { DEFAULT_COUNTRY_KEY, LOGS_PANEL_VISUALIZATIONS, parseCountryKey, type LogsPanelVisualization } from '#lib/dashboards/country-map.ts';
	import ChartColumnIcon from '@lucide/svelte/icons/chart-column';
	import EarthIcon from '@lucide/svelte/icons/earth';
	import * as m from '#lib/paraglide/messages.js';

	let {
		visualization,
		countryKey,
		onApply
	}: {
		visualization: LogsPanelVisualization;
		/** The panel's stored `countryKey`, unvalidated. */
		countryKey: unknown;
		onApply: (visualization: LogsPanelVisualization, countryKey: string) => void;
	} = $props();

	const ICONS = { volume: ChartColumnIcon, countryMap: EarthIcon } as const;
	const LABELS = { volume: m.logsVisualization_volume, countryMap: m.logsVisualization_countryMap } as const;

	let open = $state(false);
	let draftVisualization = $state<LogsPanelVisualization>('volume');
	let draftKey = $state('');

	// Re-seeded from the saved values each time this opens - see YAxisBoundsPopover.svelte.
	$effect(() => {
		if (open) {
			draftVisualization = visualization;
			draftKey = parseCountryKey(countryKey);
		}
	});

	const TriggerIcon = $derived(ICONS[visualization]);

	function apply(): void {
		onApply(draftVisualization, draftKey);
		open = false;
	}
</script>

<Popover.Root bind:open>
	<Popover.Trigger>
		{#snippet child({ props })}
			<Button {...props} variant="ghost" size="icon-sm" class="text-muted-foreground hover:text-foreground shrink-0" title={m.panelVisualization_menu()}>
				<TriggerIcon />
			</Button>
		{/snippet}
	</Popover.Trigger>
	<Popover.Content class="w-72" align="end">
		<p class="mb-2 text-sm font-medium">{m.panelVisualization_menu()}</p>
		<div class="grid grid-cols-2 gap-1" role="radiogroup" aria-label={m.panelVisualization_menu()}>
			{#each LOGS_PANEL_VISUALIZATIONS as option (option)}
				{@const Icon = ICONS[option]}
				<Button
					variant={draftVisualization === option ? 'secondary' : 'ghost'}
					size="sm"
					role="radio"
					aria-checked={draftVisualization === option}
					class="justify-start"
					onclick={() => (draftVisualization = option)}
				>
					<Icon class="size-4" />
					{LABELS[option]()}
				</Button>
			{/each}
		</div>
		{#if draftVisualization === 'countryMap'}
			<label class="mt-3 block text-xs font-medium" for="country-key">{m.logsVisualization_countryKey()}</label>
			<Input id="country-key" bind:value={draftKey} placeholder={DEFAULT_COUNTRY_KEY} class="mt-1 h-8 font-mono text-xs" />
			<p class="text-muted-foreground mt-1 text-xs">{m.logsVisualization_countryKeyHint()}</p>
		{/if}
		<div class="mt-3 flex justify-end">
			<Button size="sm" onclick={apply}>{m.logsVisualization_apply()}</Button>
		</div>
	</Popover.Content>
</Popover.Root>
