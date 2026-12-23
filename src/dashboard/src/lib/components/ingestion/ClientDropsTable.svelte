<script lang="ts">
	// Spans and log records an app's OpenTelemetry SDK dropped before sending them, per service,
	// from the SDK's own batch-processor counters (Flare.Api's ClientDropsQueryBuilder). Tells
	// "Flare lost it" apart from "the app never sent it". Only apps that opted in report these
	// (ReportDroppedTelemetry in Flare.OpenTelemetry/Flare.Maui, or the otel.sdk.experimental
	// meter added by hand), so an empty table says nothing about apps that didn't.
	import * as Table from '#lib/components/ui/table/index.ts';
	import * as Empty from '#lib/components/ui/empty/index.ts';
	import { ingestionContext } from '#lib/ingestion/context.ts';
	import { formatCount, signalLabel } from '#lib/ingestion/format.ts';
	import type { ClientDropsEntry } from '#lib/pipeline-api.ts';
	import * as m from '#lib/paraglide/messages.js';

	const ingestion = ingestionContext.get();

	const entries = $derived(ingestion.clientDrops?.entries ?? []);

	function dropped(e: ClientDropsEntry): number {
		return e.queueFull + e.alreadyShutdown;
	}

	function dropPercent(e: ClientDropsEntry): string {
		const total = e.processed + dropped(e);
		if (total === 0) return '—';
		const pct = (dropped(e) / total) * 100;
		if (pct === 0) return '0%';
		// Any drop at all must not round to "0%".
		return pct > 0 && pct < 0.1 ? '<0.1%' : `${pct.toFixed(pct < 10 ? 1 : 0)}%`;
	}
</script>

<div class="px-4 pb-4">
	<h2 class="mb-1 text-sm font-medium">{m.clientDrops_heading()}</h2>
	<p class="text-muted-foreground mb-2 text-xs">{m.clientDrops_description()}</p>
	{#if ingestion.clientDropsError}
		<p class="text-destructive text-sm">{ingestion.clientDropsError}</p>
	{:else if entries.length === 0}
		<Empty.Root>
			<Empty.Header>
				<Empty.Title>{m.clientDrops_emptyTitle()}</Empty.Title>
				<Empty.Description>{m.clientDrops_emptyDescription()}</Empty.Description>
			</Empty.Header>
		</Empty.Root>
	{:else}
		<Table.Root>
			<Table.Header>
				<Table.Row>
					<Table.Head>{m.clientDrops_serviceColumn()}</Table.Head>
					<Table.Head>{m.clientDrops_signalColumn()}</Table.Head>
					<Table.Head class="text-right">{m.clientDrops_sentColumn()}</Table.Head>
					<Table.Head class="text-right">{m.clientDrops_queueFullColumn()}</Table.Head>
					<Table.Head class="text-right">{m.clientDrops_afterShutdownColumn()}</Table.Head>
					<Table.Head class="text-right">{m.clientDrops_dropRateColumn()}</Table.Head>
				</Table.Row>
			</Table.Header>
			<Table.Body>
				{#each entries as entry (`${entry.serviceName}\u0000${entry.signal}`)}
					{@const tone = dropped(entry) > 0 ? 'text-warning' : 'text-muted-foreground'}
					<Table.Row>
						<Table.Cell class="max-w-48 truncate font-mono text-xs" title={entry.serviceName}>{entry.serviceName}</Table.Cell>
						<Table.Cell>{signalLabel(entry.signal)}</Table.Cell>
						<Table.Cell class="text-right tabular-nums">{formatCount(entry.processed)}</Table.Cell>
						<Table.Cell class="text-right tabular-nums {entry.queueFull > 0 ? 'text-warning' : 'text-muted-foreground'}">{formatCount(entry.queueFull)}</Table.Cell>
						<Table.Cell class="text-right tabular-nums {entry.alreadyShutdown > 0 ? 'text-warning' : 'text-muted-foreground'}">{formatCount(entry.alreadyShutdown)}</Table.Cell>
						<Table.Cell class="text-right tabular-nums {tone}">{dropPercent(entry)}</Table.Cell>
					</Table.Row>
				{/each}
			</Table.Body>
		</Table.Root>
	{/if}
</div>
