<script lang="ts">
	// Database statements ranked by p95, total time, calls or errors over a window. The N+1 tab
	// lists statements repeated inside one trace; this one also shows a slow query that runs
	// once per request. See DbStatementQueryBuilder.cs.
	import { onMount } from 'svelte';
	import { withBase } from '#lib/paths.ts';
	import { getDbStatements, type DbStatementSort, type DbStatementsResponse } from '#lib/db-statements-api.ts';
	import { SERVICES_WINDOW_PRESETS, servicesWindowPresetLabel, type ServicesWindowPreset } from '#lib/services/state.svelte.ts';
	import { formatRequestRate } from '#lib/services/format.ts';
	import { formatDurationNano } from '#lib/traces/duration.ts';
	import { formatCount } from '#lib/ingestion/format.ts';
	import { formatPercent } from '#lib/indexing/format.ts';
	import TracesViewTabs from '#lib/components/traces/TracesViewTabs.svelte';
	import SortableHead from '#lib/components/external-apis/SortableHead.svelte';
	import * as Select from '#lib/components/ui/select/index.ts';
	import * as Table from '#lib/components/ui/table/index.ts';
	import { Input } from '#lib/components/ui/input/index.ts';
	import { Button } from '#lib/components/ui/button/index.ts';
	import { Spinner } from '#lib/components/ui/spinner/index.ts';
	import ClockIcon from '@lucide/svelte/icons/clock';
	import RefreshCwIcon from '@lucide/svelte/icons/refresh-cw';
	import * as m from '#lib/paraglide/messages.js';

	// Sentinel for "all" - bits-ui's Select can't carry an empty-string item value.
	const ALL = '__all__';

	let windowPreset = $state<ServicesWindowPreset>('1h');
	let service = $state('');
	let system = $state('');
	let search = $state('');
	let sortBy = $state<DbStatementSort>('P95');
	let response = $state.raw<DbStatementsResponse | null>(null);
	let loading = $state(false);
	let error = $state<string | null>(null);
	let controller: AbortController | undefined;

	const filtered = $derived(service !== '' || system !== '' || search.trim() !== '');

	async function load() {
		controller?.abort();
		const mine = (controller = new AbortController());
		loading = true;
		error = null;
		try {
			const windowMinutes = SERVICES_WINDOW_PRESETS.find((p) => p.value === windowPreset)?.minutes ?? 60;
			response = await getDbStatements({ windowMinutes, service, system, search: search.trim(), sortBy }, mine.signal);
		} catch (e) {
			if (mine.signal.aborted) return;
			error = e instanceof Error ? e.message : String(e);
		} finally {
			if (controller === mine) loading = false;
		}
	}

	// Sorted by the server, always highest first: the list is capped, so re-sorting the
	// loaded rows would rank the wrong set.
	function setSort(next: DbStatementSort) {
		if (next === sortBy) return;
		sortBy = next;
		void load();
	}

	onMount(() => {
		void load();
		return () => controller?.abort();
	});
</script>

<svelte:head>
	<title>{m.dbStatementsPage_title()}</title>
</svelte:head>

{#snippet sortHead(label: string, sort: DbStatementSort)}
	<SortableHead {label} align="right" active={sortBy === sort} descending onSort={() => setSort(sort)} />
{/snippet}

{#snippet picker(value: string, all: string, options: string[], onPick: (value: string) => void)}
	<Select.Root type="single" value={value || ALL} onValueChange={(v) => onPick(v === ALL ? '' : v)}>
		<Select.Trigger class="w-auto" aria-label={all}>{value || all}</Select.Trigger>
		<Select.Content>
			<Select.Item value={ALL} label={all} />
			{#each options as option (option)}
				<Select.Item value={option} label={option} />
			{/each}
		</Select.Content>
	</Select.Root>
{/snippet}

<div class="flex h-full flex-col overflow-y-auto">
	<div class="bg-background sticky top-0 z-10 flex flex-wrap items-center gap-2 border-b px-4 py-2">
		<TracesViewTabs activeTab="database" />
		<Input
			class="ml-auto w-48"
			placeholder={m.dbStatementsPage_searchPlaceholder()}
			aria-label={m.dbStatementsPage_searchPlaceholder()}
			bind:value={search}
			onkeydown={(e) => e.key === 'Enter' && load()}
		/>
		{@render picker(service, m.dbStatementsPage_allServices(), response?.services ?? [], (v) => {
			service = v;
			void load();
		})}
		{@render picker(system, m.dbStatementsPage_allSystems(), response?.systems ?? [], (v) => {
			system = v;
			void load();
		})}
		<Select.Root
			type="single"
			value={windowPreset}
			onValueChange={(v) => {
				if (!v) return;
				windowPreset = v as ServicesWindowPreset;
				void load();
			}}
		>
			<Select.Trigger class="w-auto">
				<ClockIcon data-icon="inline-start" />
				{servicesWindowPresetLabel(windowPreset)}
			</Select.Trigger>
			<Select.Content>
				{#each SERVICES_WINDOW_PRESETS as preset (preset.value)}
					<Select.Item value={preset.value} label={servicesWindowPresetLabel(preset.value)} />
				{/each}
			</Select.Content>
		</Select.Root>
		<Button size="sm" onclick={load} disabled={loading}>
			{#if loading}
				<Spinner class="size-4" data-icon="inline-start" />
			{:else}
				<RefreshCwIcon data-icon="inline-start" />
			{/if}
			{m.dbStatementsPage_refresh()}
		</Button>
	</div>

	<p class="text-muted-foreground px-4 pt-3 text-sm">{m.dbStatementsPage_intro()}</p>

	{#if error}
		<p class="text-destructive px-4 py-3 text-sm">{error}</p>
	{:else if response && response.statements.length === 0}
		<p class="text-muted-foreground px-4 py-6 text-sm">
			{filtered ? m.dbStatementsPage_noMatches() : m.dbStatementsPage_empty()}
		</p>
	{:else if response}
		<div class="p-4">
			<Table.Root>
				<Table.Header>
					<Table.Row>
						<Table.Head>{m.dbStatementsPage_colStatement()}</Table.Head>
						<Table.Head>{m.dbStatementsPage_colService()}</Table.Head>
						<Table.Head>{m.dbStatementsPage_colSystem()}</Table.Head>
						{@render sortHead(m.dbStatementsPage_colRate(), 'CallCount')}
						{@render sortHead(m.dbStatementsPage_colErrors(), 'ErrorCount')}
						<Table.Head class="text-right">{m.dbStatementsPage_colP50()}</Table.Head>
						{@render sortHead(m.dbStatementsPage_colP95(), 'P95')}
						<Table.Head class="text-right">{m.dbStatementsPage_colP99()}</Table.Head>
						{@render sortHead(m.dbStatementsPage_colTotal(), 'TotalDuration')}
						<Table.Head></Table.Head>
					</Table.Row>
				</Table.Header>
				<Table.Body>
					{#each response.statements as s (s.serviceName + '\u0000' + s.system + '\u0000' + s.statement)}
						<Table.Row>
							<Table.Cell class="max-w-xl truncate font-mono text-xs" title={s.statement}>{s.statement}</Table.Cell>
							<Table.Cell class="whitespace-nowrap">{s.serviceName || '—'}</Table.Cell>
							<Table.Cell class="text-muted-foreground whitespace-nowrap">{s.system}</Table.Cell>
							<Table.Cell class="text-right tabular-nums" title={formatCount(s.callCount)}>
								{m.servicesTable_requestRateValue({ rate: formatRequestRate(s.perSecond) })}
							</Table.Cell>
							<Table.Cell
								class="text-right tabular-nums {s.errorCount > 0 ? 'text-destructive' : ''}"
								title={formatPercent((s.errorCount / Math.max(1, s.callCount)) * 100)}
							>
								{formatCount(s.errorCount)}
							</Table.Cell>
							<Table.Cell class="text-right tabular-nums">{formatDurationNano(s.p50Ms * 1_000_000)}</Table.Cell>
							<Table.Cell class="text-right tabular-nums">{formatDurationNano(s.p95Ms * 1_000_000)}</Table.Cell>
							<Table.Cell class="text-right tabular-nums">{formatDurationNano(s.p99Ms * 1_000_000)}</Table.Cell>
							<Table.Cell class="text-right tabular-nums">{formatDurationNano(s.totalDurationMs * 1_000_000)}</Table.Cell>
							<Table.Cell class="text-right whitespace-nowrap">
								<a class="text-primary text-sm hover:underline" href={withBase(`/traces/${s.slowestTraceId}?span=${s.slowestSpanId}`)}>
									{m.dbStatementsPage_slowestTrace()}
								</a>
							</Table.Cell>
						</Table.Row>
					{/each}
				</Table.Body>
			</Table.Root>
			{#if response.truncated}
				<p class="text-muted-foreground pt-3 text-xs">{m.dbStatementsPage_truncated({ count: response.statements.length })}</p>
			{/if}
		</div>
	{/if}
</div>
