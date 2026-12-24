<script lang="ts">
	import { withBase } from '#lib/paths.ts';
	import { page } from '$app/state';
	import { goto } from '$app/navigation';
	import { buildDashboardUrlSearch } from '#lib/dashboards/url-state.ts';
	import { isReportSearch, markReportReady } from '#lib/dashboards/report-mode.ts';
	import { onMount, onDestroy } from 'svelte';
	import { authContext } from '#lib/auth/context.ts';
	import { DashboardViewerState } from '#lib/dashboards/viewer.svelte.ts';
	import { REFRESH_INTERVALS, refreshIntervalLabel, type RefreshInterval } from '#lib/dashboards/refresh-intervals.ts';
	import { getChromeVisibilityContext } from '#lib/chrome/context.svelte.ts';
	import DashboardGrid from '#lib/components/dashboards/DashboardGrid.svelte';
	import DashboardRowSection from '#lib/components/dashboards/DashboardRowSection.svelte';
	import { panelsInRow } from '#lib/dashboards/layout.ts';
	import AddPanelDialog from '#lib/components/dashboards/AddPanelDialog.svelte';
	import ManageVariablesDialog from '#lib/components/dashboards/ManageVariablesDialog.svelte';
	import DashboardSchedulesDialog from '#lib/components/dashboards/DashboardSchedulesDialog.svelte';
	import VariableTextbox from '#lib/components/dashboards/VariableTextbox.svelte';
	import VariableMultiPicker from '#lib/components/dashboards/VariableMultiPicker.svelte';
	import * as Empty from '#lib/components/ui/empty/index.ts';
	import * as Select from '#lib/components/ui/select/index.ts';
	import { Button } from '#lib/components/ui/button/index.ts';
	import { Spinner } from '#lib/components/ui/spinner/index.ts';
	import { TIME_RANGE_PRESETS, presetLabel, type TimeRangePreset } from '#lib/logs/time-range.ts';
	import LayoutDashboardIcon from '@lucide/svelte/icons/layout-dashboard';
	import ArrowLeftIcon from '@lucide/svelte/icons/arrow-left';
	import PencilIcon from '@lucide/svelte/icons/pencil';
	import PlusIcon from '@lucide/svelte/icons/plus';
	import Rows3Icon from '@lucide/svelte/icons/rows-3';
	import ClockIcon from '@lucide/svelte/icons/clock';
	import SlidersHorizontalIcon from '@lucide/svelte/icons/sliders-horizontal';
	import RefreshCwIcon from '@lucide/svelte/icons/refresh-cw';
	import CalendarClockIcon from '@lucide/svelte/icons/calendar-clock';
	import HomeIcon from '@lucide/svelte/icons/home';
	import Maximize2Icon from '@lucide/svelte/icons/maximize-2';
	import Minimize2Icon from '@lucide/svelte/icons/minimize-2';
	import type { DashboardPanel, DashboardVariable } from '#lib/dashboards-api.ts';
	import { variableOptionLabel } from '#lib/dashboards/variables.ts';
	import * as m from '#lib/paraglide/messages.js';
	import { startPageTour } from '#lib/tour/page.ts';
	import { dashboardTour } from '#lib/tour/tours/dashboard.ts';

	const auth = authContext.get();
	const viewer = new DashboardViewerState();
	let addPanelOpen = $state(false);
	/** Which section AddPanelDialog adds into - `null` for the ungrouped area (the toolbar's
	 *  "Add panel"), a row id when opened from that row's own header. */
	let addPanelRowId = $state<string | null>(null);
	let manageVariablesOpen = $state(false);
	let schedulesOpen = $state(false);

	// Full-screen/TV mode: hides AppNav (via the layout-provided chrome signal - see
	// #lib/chrome/context.svelte.ts) and asks the browser's Fullscreen API to fill the screen with
	// just this route's own root element, for wall-mounted displays. `isFullscreen` mirrors
	// `document.fullscreenElement` rather than being toggled directly, so it stays correct
	// however fullscreen ends - our own button, the browser's native Escape handling, or the
	// user hitting F11 - since all three fire the same `fullscreenchange` event.
	const chrome = getChromeVisibilityContext();
	// Scheduled-report render (ADR-0142): a read-only view with no toolbar, every row open, every panel loaded.
	const reportMode = isReportSearch(page.url.searchParams);
	let rootEl = $state<HTMLDivElement>();
	let isFullscreen = $state(false);
	// Safari's un-prefixed detection lags; requestFullscreen()/exitFullscreen() are still
	// called through the standard API below and simply no-op (button hidden) where absent.
	const fullscreenSupported = typeof document !== 'undefined' && document.fullscreenEnabled;

	function handleFullscreenChange(): void {
		isFullscreen = document.fullscreenElement === rootEl;
		chrome.hidden = isFullscreen;
	}

	function toggleFullscreen(): void {
		if (isFullscreen) {
			void document.exitFullscreen();
		} else {
			void rootEl?.requestFullscreen();
		}
	}

	// Mirror variable selections + the time-range override into the URL (url-state.ts) so a
	// shared link reproduces this view. Held back until load() has hydrated from the URL,
	// otherwise the first write would wipe the incoming params.
	let urlSyncReady = $state(false);
	$effect(() => {
		if (!urlSyncReady) return;
		const search = buildDashboardUrlSearch(page.url.searchParams, viewer.timeRangeOverride, viewer.variables, viewer.variableValues, viewer.dashboard?.layout.defaultTimeRange ?? null);
		if (search !== page.url.search) void goto(page.url.pathname + search, { shallow: true, replace: true, state: page.state });
	});

	let stopTour: (() => void) | undefined;

	onMount(() => {
		if (reportMode) chrome.hidden = true;
		// Report mode renders a dashboard for a scheduled PDF/image, so nothing may cover it.
		else stopTour = startPageTour(dashboardTour);
		void viewer
			.load(page.params.id!, page.url.searchParams)
			.then(() => (urlSyncReady = true))
			.finally(() => {
				if (reportMode) markReportReady();
			});
		document.addEventListener('fullscreenchange', handleFullscreenChange);
	});

	onDestroy(() => {
		stopTour?.();
		viewer.dispose();
		document.removeEventListener('fullscreenchange', handleFullscreenChange);
		// Leaving the route (not just toggling off) must always give the nav back, even if
		// the browser is still mid-fullscreen (e.g. navigating away via a keyboard shortcut).
		if (document.fullscreenElement === rootEl) void document.exitFullscreen();
		chrome.hidden = false;
	});

	// Same "fixed-duration presets only" set Traces'/Metrics' own toolbars offer - see
	// DashboardViewerState.timeRangeOverride's own remarks on why this can't cover an
	// absolute custom range (TracesExplorerState has no customRange concept at all).
	const OVERRIDE_OFF = '__off__';
	const overridePresets = TIME_RANGE_PRESETS.filter((p) => p.value !== 'custom');
	const overrideLabel = $derived(
		viewer.timeRangeOverride ? presetLabel(viewer.timeRangeOverride) : m.dashboardViewer_timeRangeOverrideOff()
	);

	function handleOverrideChange(value: string): void {
		viewer.setTimeRangeOverride(value === OVERRIDE_OFF ? null : (value as TimeRangePreset));
	}

	// Dashboard variables (docs-internal/adr/0025-dashboard-variables.md) - any number of
	// them, each rendering its own dropdown with the same OVERRIDE_OFF-sentinel shape as the
	// time-range override above ("All" meaning this variable isn't currently narrowing
	// anything). A `multi` variable (ADR-0058) gets VariableMultiPicker's checkbox list instead.
	const VARIABLE_OFF = '__all__';

	function variableLabel(variable: DashboardVariable): string {
		const value = viewer.variableValues[variable.id]?.[0];
		return value === undefined ? m.dashboardViewer_variableAll() : variableOptionLabel(variable, value);
	}

	function handleVariableChange(variableId: string, value: string): void {
		viewer.setVariableValues(variableId, value === VARIABLE_OFF ? [] : [value]);
	}

	function handleRefreshIntervalChange(value: string): void {
		viewer.setRefreshInterval(value as RefreshInterval);
	}

	function openAddPanel(rowId: string | null): void {
		addPanelRowId = rowId;
		addPanelOpen = true;
	}

	function handleAddRow(): void {
		void viewer.addRow(m.dashboardRow_defaultTitle({ number: viewer.rows.length + 1 }));
	}

	const allPanels = $derived(viewer.dashboard?.layout.panels ?? []);
	const ungroupedPanels = $derived(panelsInRow(allPanels, viewer.rows, null));
</script>

<svelte:head>
	<title>{viewer.dashboard ? `Flare — ${viewer.dashboard.name}` : m.dashboardsPage_title()}</title>
</svelte:head>

<div class="flex h-full flex-col" bind:this={rootEl}>
	<div class="flex flex-wrap items-center gap-2 border-b px-4 py-3">
		{#if !reportMode}
			<Button variant="ghost" size="icon-sm" href={withBase('/dashboards')} title={m.dashboardViewer_back()}>
				<ArrowLeftIcon />
			</Button>
		{/if}
		<div class="min-w-0">
			<h1 class="truncate text-sm font-semibold">{viewer.dashboard?.name ?? ''}</h1>
			{#if viewer.dashboard?.description}
				<p class="text-muted-foreground truncate text-xs">{viewer.dashboard.description}</p>
			{/if}
		</div>

		{#if viewer.dashboard && !reportMode}
			<div class="ml-auto flex items-center gap-2">
				<div class="contents" data-tour="dashboard-home">
					<Button
						variant={viewer.isHome ? 'secondary' : 'ghost'}
						size="icon-sm"
						title={viewer.isHome ? m.dashboardViewer_unsetHome() : m.dashboardViewer_setHome()}
						onclick={() => viewer.toggleHome()}
					>
						<HomeIcon />
					</Button>
				</div>

				<div class="contents" data-tour="dashboard-refresh">
					<Select.Root type="single" value={viewer.refreshInterval} onValueChange={(v) => v && handleRefreshIntervalChange(v)}>
						<Select.Trigger class="w-auto" title={m.dashboardViewer_refreshIntervalTitle()}>
							<RefreshCwIcon data-icon="inline-start" />
							{refreshIntervalLabel(viewer.refreshInterval)}
						</Select.Trigger>
						<Select.Content>
							{#each REFRESH_INTERVALS as interval (interval.value)}
								<Select.Item value={interval.value} label={refreshIntervalLabel(interval.value)} />
							{/each}
						</Select.Content>
					</Select.Root>
				</div>

				<div class="contents" data-tour="dashboard-time-range">
					<Select.Root type="single" value={viewer.timeRangeOverride ?? OVERRIDE_OFF} onValueChange={(v) => v && handleOverrideChange(v)}>
						<Select.Trigger class="w-auto" title={m.dashboardViewer_timeRangeOverrideTitle()}>
							<ClockIcon data-icon="inline-start" />
							{overrideLabel}
						</Select.Trigger>
						<Select.Content>
							<Select.Item value={OVERRIDE_OFF} label={m.dashboardViewer_timeRangeOverrideOff()} />
							{#each overridePresets as preset (preset.value)}
								<Select.Item value={preset.value} label={presetLabel(preset.value)} />
							{/each}
						</Select.Content>
					</Select.Root>
				</div>

				<div class="contents" data-tour="dashboard-variables">
					{#each viewer.variables as variable (variable.id)}
						{#if variable.sourceKind === 'Textbox'}
							<VariableTextbox {variable} value={viewer.variableValues[variable.id]?.[0] ?? ''} onCommit={(v) => viewer.setVariableValues(variable.id, v ? [v] : [])} />
						{:else if variable.multi}
							<VariableMultiPicker
								{variable}
								options={viewer.variableOptions[variable.id] ?? []}
								selected={viewer.variableValues[variable.id] ?? []}
								onChange={(values) => viewer.setVariableValues(variable.id, values)}
							/>
						{:else}
							<Select.Root
								type="single"
								value={viewer.variableValues[variable.id]?.[0] ?? VARIABLE_OFF}
								onValueChange={(v) => v && handleVariableChange(variable.id, v)}
							>
								<Select.Trigger class="w-auto" title={variable.description || variable.name}>
									<SlidersHorizontalIcon data-icon="inline-start" />
									{variable.name}: {variableLabel(variable)}
								</Select.Trigger>
								<Select.Content>
									<Select.Item value={VARIABLE_OFF} label={m.dashboardViewer_variableAll()} />
									{#each viewer.variableOptions[variable.id] ?? [] as option (option)}
										<Select.Item value={option} label={variableOptionLabel(variable, option)} />
									{/each}
								</Select.Content>
							</Select.Root>
						{/if}
					{/each}
				</div>

				{#if auth.canMutateDashboard(viewer.dashboard?.ownerUserId ?? null)}
					<div class="contents" data-tour="dashboard-schedules">
						<Button variant="ghost" size="icon-sm" title={m.schedule_open()} onclick={() => (schedulesOpen = true)}>
							<CalendarClockIcon />
						</Button>
					</div>
					{#if viewer.editing}
						{#if viewer.timeRangeOverride !== (viewer.dashboard?.layout.defaultTimeRange ?? null)}
							<Button variant="outline" size="sm" onclick={() => viewer.setDefaultTimeRange(viewer.timeRangeOverride)}>
								<ClockIcon data-icon="inline-start" />
								{viewer.timeRangeOverride ? m.dashboardViewer_saveDefaultRange() : m.dashboardViewer_clearDefaultRange()}
							</Button>
						{/if}
						<div class="contents" data-tour="dashboard-manage-variables">
							<Button variant="outline" size="sm" onclick={() => (manageVariablesOpen = true)}>
								<SlidersHorizontalIcon data-icon="inline-start" />
								{m.dashboardViewer_manageVariables()}
							</Button>
						</div>

						<div class="contents" data-tour="dashboard-add-row">
							<Button variant="outline" size="sm" onclick={handleAddRow}>
								<Rows3Icon data-icon="inline-start" />
								{m.dashboardViewer_addRow()}
							</Button>
						</div>

						<div class="contents" data-tour="dashboard-add-panel">
							<Button variant="outline" size="sm" onclick={() => openAddPanel(null)}>
								<PlusIcon data-icon="inline-start" />
								{m.dashboardViewer_addPanel()}
							</Button>
						</div>
					{/if}

					<div class="contents" data-tour="dashboard-edit">
						<Button
							variant={viewer.editing ? 'secondary' : 'outline'}
							size="sm"
							onclick={() => viewer.setEditing(!viewer.editing)}
						>
							<PencilIcon data-icon="inline-start" />
							{viewer.editing ? m.dashboardViewer_doneEditing() : m.dashboardViewer_edit()}
						</Button>
					</div>
				{/if}

				{#if fullscreenSupported}
					<div class="contents" data-tour="dashboard-fullscreen">
						<Button
							variant="ghost"
							size="icon-sm"
							title={isFullscreen ? m.dashboardViewer_exitFullscreen() : m.dashboardViewer_fullscreen()}
							onclick={toggleFullscreen}
						>
							{#if isFullscreen}
								<Minimize2Icon />
							{:else}
								<Maximize2Icon />
							{/if}
						</Button>
					</div>
				{/if}
			</div>
		{/if}
	</div>

	{#if viewer.loading}
		<div class="flex flex-1 items-center justify-center">
			<Spinner />
		</div>
	{:else if viewer.error}
		<div class="flex flex-1 items-center justify-center">
			<p class="text-destructive text-sm">{viewer.error}</p>
		</div>
	{:else if !viewer.dashboard}
		<div class="flex flex-1 items-center justify-center">
			<p class="text-muted-foreground text-sm">{m.dashboardViewer_notFound()}</p>
		</div>
	{:else if allPanels.length === 0 && viewer.rows.length === 0}
		<Empty.Root class="flex-1">
			<Empty.Header>
				<Empty.Media>
					<LayoutDashboardIcon class="text-muted-foreground size-8" />
				</Empty.Media>
				<Empty.Title>{m.dashboardViewer_emptyTitle()}</Empty.Title>
				<Empty.Description>{m.dashboardViewer_emptyDescription()}</Empty.Description>
			</Empty.Header>
			<Empty.Content>
				{#if auth.canMutateDashboard(viewer.dashboard.ownerUserId)}
					<Button size="sm" onclick={() => openAddPanel(null)}>
						<PlusIcon data-icon="inline-start" />
						{m.dashboardViewer_addPanel()}
					</Button>
				{/if}
			</Empty.Content>
		</Empty.Root>
	{:else}
		<div class="min-h-0 flex-1 overflow-y-auto p-4" data-tour="dashboard-panels">
			{#if ungroupedPanels.length > 0}
				{@render grid(ungroupedPanels, null)}
			{/if}
			{#each viewer.rows as row, index (row.id)}
				{@const rowPanels = panelsInRow(allPanels, viewer.rows, row.id)}
				<DashboardRowSection
					{row}
					panelCount={rowPanels.length}
					collapsed={!reportMode && viewer.collapsedRowIds.has(row.id)}
					editing={viewer.editing}
					isFirst={index === 0}
					isLast={index === viewer.rows.length - 1}
					onToggle={() => viewer.toggleRowCollapsed(row.id)}
					onRename={(title) => viewer.renameRow(row.id, title)}
					onMove={(direction) => viewer.moveRow(row.id, direction)}
					onRemove={() => viewer.removeRow(row.id)}
					onAddPanel={() => openAddPanel(row.id)}
				>
					{@render grid(rowPanels, row.id)}
				</DashboardRowSection>
			{/each}
		</div>
	{/if}
</div>

<!-- The ungrouped area and every row are each their own DashboardGrid (one gridstack
     instance per section, see panelsInRow), so this is shared rather than repeated. -->
{#snippet grid(panels: DashboardPanel[], rowId: string | null)}
	<DashboardGrid
		{panels}
		rows={viewer.rows}
		{rowId}
		editing={viewer.editing}
		timeRangeOverride={viewer.timeRangeOverride}
		variables={viewer.variables}
		variableValues={viewer.variableValues}
		refreshToken={viewer.refreshToken}
		removingPanelId={viewer.removingPanelId}
		onLayoutChange={(changes) => viewer.updateLayout(changes)}
		onRemove={(id) => viewer.removePanel(id)}
		onRename={(id, title) => viewer.renamePanel(id, title)}
		onSetDescription={(id, description) => viewer.setPanelDescription(id, description)}
		onSetText={(id, markdown) => viewer.setPanelText(id, markdown)}
		onDuplicate={(id) => viewer.duplicatePanel(id)}
		onExport={(id) => viewer.exportPanel(id)}
		onToggleVariable={(id, variableId, excluded) => viewer.setPanelVariableExcluded(id, variableId, excluded)}
		onSetRepeat={(id, variableId, direction) => viewer.setPanelRepeat(id, variableId, direction)}
		onSetYAxisBounds={(id, min, max, scale) => viewer.setPanelYAxisBounds(id, min, max, scale)}
		onSetThresholds={(id, thresholds) => viewer.setPanelThresholds(id, thresholds)}
		onSetVisualization={(id, visualization, reducer) => viewer.setPanelVisualization(id, visualization, reducer)}
		onSetLogsVisualization={(id, visualization, countryKey) => viewer.setLogsPanelVisualization(id, visualization, countryKey)}
		onSetStacking={(id, stacking) => viewer.setPanelStacking(id, stacking)}
		onSetColumnUnits={(id, columnUnits) => viewer.setPanelColumnUnits(id, columnUnits)}
		onSetDecimals={(id, decimals) => viewer.setPanelDecimals(id, decimals)}
		onSetLegend={(id, legendPosition, seriesColors, legendFormat) => viewer.setPanelLegend(id, legendPosition, seriesColors, legendFormat)}
		onMoveToRow={(id, target) => viewer.movePanelToRow(id, target)}
	/>
{/snippet}

<AddPanelDialog
	bind:open={addPanelOpen}
	existingPanels={panelsInRow(allPanels, viewer.rows, addPanelRowId)}
	onAdd={(panel) => viewer.addPanel({ ...panel, rowId: addPanelRowId ?? undefined })}
/>
<ManageVariablesDialog bind:open={manageVariablesOpen} {viewer} />
<DashboardSchedulesDialog bind:open={schedulesOpen} {viewer} />
