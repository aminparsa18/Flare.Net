<script lang="ts">
	// Create/edit pipeline rule. Same Dialog-not-Sheet shape AlertRuleFormDialog.svelte's
	// own comment explains - a bounded form, not a detail viewer.
	import { onMount } from 'svelte';
	import * as Dialog from '#lib/components/ui/dialog/index.ts';
	import * as Select from '#lib/components/ui/select/index.ts';
	import { Button } from '#lib/components/ui/button/index.ts';
	import { Input } from '#lib/components/ui/input/index.ts';
	import { Textarea } from '#lib/components/ui/textarea/index.ts';
	import { Switch } from '#lib/components/ui/switch/index.ts';
	import { Spinner } from '#lib/components/ui/spinner/index.ts';
	import { Badge } from '#lib/components/ui/badge/index.ts';
	import PopoverMultiSelect from '#lib/components/logs/PopoverMultiSelect.svelte';
	import { pipelineRulesContext } from '#lib/pipeline-rules/context.ts';
	import { getGeoIpStatus, previewDraftPipelineRule, type GeoIpStatus, type PipelineRuleRequest, type PipelineRuleAction, type RuleActionKind, type PipelineRulePreviewResult, type PipelineRulePreviewMatch } from '#lib/pipeline-rules-api.ts';
	import { aggregateLogs } from '#lib/api.ts';
	import { SEVERITY_BUCKETS, severityBucketLabel, severityNumbersForBucket } from '#lib/logs/severity.ts';
	import * as m from '#lib/paraglide/messages.js';
	import PlusIcon from '@lucide/svelte/icons/plus';
	import Trash2Icon from '@lucide/svelte/icons/trash-2';
	import TriangleAlertIcon from '@lucide/svelte/icons/triangle-alert';

	/** A form-editable draft of one `PipelineRuleAction` - flat fields regardless of `kind`, converted to the kind-specific wire shape in `buildRequest()`. `pattern` is only meaningful for the regex kinds, `replacement` only for `RedactRegex`, `keyPrefix` only for `ParseJson`/`GeoIp`, `maxDepth`/`maxKeys` only for `ParseJson` (null = server default). */
	interface ActionDraft {
		kind: RuleActionKind;
		sourceAttributeKey: string;
		pattern: string;
		replacement: string;
		keyPrefix: string;
		maxDepth: number | null;
		maxKeys: number | null;
	}

	function newActionDraft(): ActionDraft {
		return { kind: 'ExtractRegex', sourceAttributeKey: '', pattern: '', replacement: '***', keyPrefix: '', maxDepth: null, maxKeys: null };
	}

	function draftFromAction(action: PipelineRuleAction): ActionDraft {
		const draft = newActionDraft();
		if (action.kind === 'RedactRegex') {
			return {
				...draft,
				kind: 'RedactRegex',
				sourceAttributeKey: action.redactRegex?.sourceAttributeKey ?? '',
				pattern: action.redactRegex?.pattern ?? '',
				replacement: action.redactRegex?.replacement ?? '***'
			};
		}
		if (action.kind === 'ParseJson') {
			return {
				...draft,
				kind: 'ParseJson',
				sourceAttributeKey: action.parseJson?.sourceAttributeKey ?? '',
				keyPrefix: action.parseJson?.keyPrefix ?? '',
				maxDepth: action.parseJson?.maxDepth ?? null,
				maxKeys: action.parseJson?.maxKeys ?? null
			};
		}
		if (action.kind === 'GeoIp') {
			return {
				...draft,
				kind: 'GeoIp',
				sourceAttributeKey: action.geoIp?.sourceAttributeKey ?? '',
				keyPrefix: action.geoIp?.keyPrefix ?? ''
			};
		}
		return {
			...draft,
			kind: 'ExtractRegex',
			sourceAttributeKey: action.extractRegex?.sourceAttributeKey ?? '',
			pattern: action.extractRegex?.pattern ?? ''
		};
	}

	/** The regex kinds need a pattern, `GeoIp` an attribute to read, `ParseJson` nothing. Limits aren't checked here - the server's `Validate` rejects out-of-range ones with a specific message. */
	function isActionComplete(action: ActionDraft): boolean {
		if (action.kind === 'GeoIp') return action.sourceAttributeKey.trim().length > 0;
		return action.kind === 'ParseJson' || action.pattern.trim().length > 0;
	}

	function kindLabel(kind: RuleActionKind): string {
		if (kind === 'RedactRegex') return m.pipelineRuleForm_kindRedact();
		if (kind === 'ParseJson') return m.pipelineRuleForm_kindParseJson();
		if (kind === 'GeoIp') return m.pipelineRuleForm_kindGeoIp();
		return m.pipelineRuleForm_kindExtract();
	}

	/** A cleared `<input type="number">` binds `null` (or `undefined`); anything non-finite goes back to "use the server default." */
	function optionalLimit(value: number | null | undefined): number | undefined {
		return value != null && Number.isFinite(value) ? value : undefined;
	}

	const pipelineRules = pipelineRulesContext.get();

	const open = $derived(pipelineRules.formTarget !== null);
	const isEdit = $derived(pipelineRules.formTarget !== null && pipelineRules.formTarget !== 'new');

	let name = $state('');
	let description = $state('');
	let enabled = $state(true);
	let services = $state<string[]>([]);
	let severityNumbers = $state<number[]>([]);
	let search = $state('');
	let actions = $state<ActionDraft[]>([newActionDraft()]);

	let previewing = $state(false);
	let previewResult = $state<PipelineRulePreviewResult | null>(null);
	let previewError = $state<string | null>(null);

	// Resets the draft whenever the dialog opens for a different target - same "only
	// transitions at open/close time" reasoning AlertRuleFormDialog.svelte's own reset
	// $effect documents. Preview state resets here too - stale sample matches from a
	// previous rule/draft shouldn't linger once the target changes.
	$effect(() => {
		const target = pipelineRules.formTarget;
		previewResult = null;
		previewError = null;
		if (target === 'new') {
			name = '';
			description = '';
			enabled = true;
			services = [];
			severityNumbers = [];
			search = '';
			actions = [newActionDraft()];
		} else if (target) {
			name = target.name;
			description = target.description;
			enabled = target.enabled;
			services = target.condition.services ? [...target.condition.services] : [];
			severityNumbers = target.condition.severityNumbers ? [...target.condition.severityNumbers] : [];
			search = target.condition.search ?? '';
			actions = target.actions.length ? target.actions.map(draftFromAction) : [newActionDraft()];
		}
	});

	// One-off wide-window aggregate to enumerate service names for the picker - same
	// approach AlertRuleFormDialog.svelte's loadKnownServices uses, duplicated rather than
	// shared for the same "no Explorer state to borrow one from" reasoning.
	let knownServices = $state<string[]>([]);
	onMount(() => {
		void loadKnownServices();
		void loadGeoIpStatus();
	});

	// Null until known (or if the request fails), so the missing-database notice only shows when it's certain.
	let geoIpStatus = $state.raw<GeoIpStatus | null>(null);
	async function loadGeoIpStatus(): Promise<void> {
		try {
			geoIpStatus = await getGeoIpStatus();
		} catch {
			// Non-critical - the form just shows no notice.
		}
	}

	async function loadKnownServices(): Promise<void> {
		try {
			const to = new Date();
			const from = new Date(to.getTime() - 7 * 24 * 60 * 60 * 1000);
			const res = await aggregateLogs({
				filter: { from: from.toISOString(), to: to.toISOString() },
				bucketWidthSeconds: 7 * 24 * 60 * 60,
				groupBy: 'Service'
			});
			knownServices = [...new Set(res.buckets.map((b) => b.groupKey).filter((k): k is string => !!k))].sort();
		} catch {
			// Non-critical - the picker just shows fewer/no options until a retry.
		}
	}

	const serviceOptions = $derived(knownServices.map((s) => ({ value: s, label: s })));
	const severityOptions = $derived(SEVERITY_BUCKETS.map((b) => ({ value: b.id, label: severityBucketLabel(b) })));
	const selectedSeverityIds = $derived(
		SEVERITY_BUCKETS.filter((b) => severityNumbersForBucket(b).every((n) => severityNumbers.includes(n))).map((b) => b.id)
	);
	function handleSeverityChange(ids: string[]): void {
		const numbers = ids.flatMap((id) => {
			const bucket = SEVERITY_BUCKETS.find((b) => b.id === id);
			return bucket ? severityNumbersForBucket(bucket) : [];
		});
		severityNumbers = [...new Set(numbers)];
	}

	/** Every field this dialog can set on `PipelineRuleCondition` empty - the same emptiness `PipelineRuleConditionMatcher`/`LogFilterMatcher` treat as "matches every log." Surfaced explicitly rather than left as a silent default - see docs-internal/adr/0033-pipeline-rules-extraction-redaction.md's no-scoping-condition safety note. */
	const matchesAllLogs = $derived(services.length === 0 && severityNumbers.length === 0 && search.trim().length === 0);

	function addAction(): void {
		actions = [...actions, newActionDraft()];
	}

	function removeAction(index: number): void {
		actions = actions.filter((_, i) => i !== index);
	}

	const canSave = $derived(
		name.trim().length > 0 && actions.length > 0 && actions.every(isActionComplete)
	);

	function buildRequest(): PipelineRuleRequest {
		return {
			name: name.trim(),
			description: description.trim(),
			enabled,
			condition: {
				services: services.length ? [...services] : undefined,
				severityNumbers: severityNumbers.length ? [...severityNumbers] : undefined,
				search: search.trim() || undefined
			},
			actions: actions.map((a): PipelineRuleAction => {
				const sourceAttributeKey = a.sourceAttributeKey.trim() || undefined;
				if (a.kind === 'RedactRegex') {
					return { kind: 'RedactRegex', redactRegex: { sourceAttributeKey, pattern: a.pattern.trim(), replacement: a.replacement } };
				}
				if (a.kind === 'ParseJson') {
					return {
						kind: 'ParseJson',
						parseJson: {
							sourceAttributeKey,
							keyPrefix: a.keyPrefix.trim() || undefined,
							maxDepth: optionalLimit(a.maxDepth),
							maxKeys: optionalLimit(a.maxKeys)
						}
					};
				}
				if (a.kind === 'GeoIp') {
					return { kind: 'GeoIp', geoIp: { sourceAttributeKey: a.sourceAttributeKey.trim(), keyPrefix: a.keyPrefix.trim() || undefined } };
				}
				return { kind: 'ExtractRegex', extractRegex: { sourceAttributeKey, pattern: a.pattern.trim() } };
			})
		};
	}

	async function handleSave(): Promise<void> {
		const target = pipelineRules.formTarget;
		const request = buildRequest();
		if (target && target !== 'new') {
			await pipelineRules.update(target.id, request);
		} else {
			await pipelineRules.create(request);
		}
	}

	// Always previews the form's current, possibly-unsaved field values via the draft
	// endpoint - even when editing a saved rule - so previewing an in-progress edit never
	// falls back to the still-saved version instead. Same reasoning
	// AlertRuleFormDialog.svelte's handleTest documents for testing a draft.
	async function handlePreview(): Promise<void> {
		previewing = true;
		previewError = null;
		try {
			previewResult = await previewDraftPipelineRule(buildRequest());
		} catch (err) {
			previewResult = null;
			previewError = err instanceof Error ? err.message : String(err);
		} finally {
			previewing = false;
		}
	}

	/** Attribute keys added or changed by the rule's actions for one preview match - `Object.entries(match.afterAttributes)` filtered down to just what differs from `match.beforeAttributes`. */
	function changedAttributes(match: PipelineRulePreviewMatch): [string, string][] {
		const keys = new Set([...Object.keys(match.beforeAttributes), ...Object.keys(match.afterAttributes)]);
		return [...keys].filter((key) => match.beforeAttributes[key] !== match.afterAttributes[key]).map((key) => [key, match.afterAttributes[key] ?? '']);
	}
</script>

<Dialog.Root {open} onOpenChange={(next) => !next && pipelineRules.closeForm()}>
	<Dialog.Content class="max-h-[85vh] w-full overflow-y-auto sm:max-w-lg">
		<Dialog.Header>
			<Dialog.Title>{isEdit ? m.pipelineRuleForm_titleEdit() : m.pipelineRuleForm_titleNew()}</Dialog.Title>
			<Dialog.Description>{m.pipelineRuleForm_description()}</Dialog.Description>
		</Dialog.Header>

		<div class="flex flex-col gap-3">
			<div class="flex flex-col gap-1">
				<span class="text-xs font-medium">{m.pipelineRuleForm_nameLabel()}</span>
				<Input bind:value={name} placeholder={m.pipelineRuleForm_namePlaceholder()} />
			</div>

			<div class="flex flex-col gap-1">
				<span class="text-xs font-medium">{m.pipelineRuleForm_descriptionLabel()}</span>
				<Textarea bind:value={description} placeholder={m.pipelineRuleForm_optionalPlaceholder()} rows={2} />
			</div>

			<div class="flex flex-col gap-1">
				<span class="text-xs font-medium">{m.pipelineRuleForm_conditionLabel()}</span>
				<div class="flex flex-wrap items-center gap-2">
					<PopoverMultiSelect
						label={m.pipelineRuleForm_serviceLabel()}
						options={serviceOptions}
						selected={services}
						onChange={(next) => (services = next)}
					/>
					<PopoverMultiSelect
						label={m.pipelineRuleForm_levelLabel()}
						options={severityOptions}
						selected={selectedSeverityIds}
						onChange={handleSeverityChange}
					/>
				</div>
				<Input bind:value={search} placeholder={m.pipelineRuleForm_searchPlaceholder()} />
				{#if matchesAllLogs}
					<div class="text-warning bg-warning/10 flex items-center gap-1.5 rounded-md px-2 py-1.5 text-xs">
						<TriangleAlertIcon class="size-3.5 shrink-0" />
						{m.pipelineRuleForm_matchesAllLogsWarning()}
					</div>
				{/if}
			</div>

			<div class="flex flex-col gap-2">
				<div class="flex items-center justify-between">
					<span class="text-xs font-medium">{m.pipelineRuleForm_actionsLabel()}</span>
					<Button variant="outline" size="sm" onclick={addAction}>
						<PlusIcon data-icon="inline-start" />
						{m.pipelineRuleForm_addAction()}
					</Button>
				</div>
				{#each actions as action, i (i)}
					<div class="flex flex-col gap-2 rounded-md border p-2">
						<div class="flex items-center gap-2">
							<Select.Root type="single" value={action.kind} onValueChange={(v) => v && (action.kind = v as RuleActionKind)}>
								<Select.Trigger class="min-w-40 shrink-0">
									{kindLabel(action.kind)}
								</Select.Trigger>
								<Select.Content>
									<Select.Item value="ExtractRegex" label={m.pipelineRuleForm_kindExtract()} />
									<Select.Item value="RedactRegex" label={m.pipelineRuleForm_kindRedact()} />
									<Select.Item value="ParseJson" label={m.pipelineRuleForm_kindParseJson()} />
									<Select.Item value="GeoIp" label={m.pipelineRuleForm_kindGeoIp()} />
								</Select.Content>
							</Select.Root>
							<Input
								bind:value={action.sourceAttributeKey}
								placeholder={action.kind === 'GeoIp' ? m.pipelineRuleForm_geoIpSourcePlaceholder() : m.pipelineRuleForm_sourcePlaceholder()}
								class="flex-1"
							/>
							<Button
								variant="ghost"
								size="icon-sm"
								class="text-destructive hover:text-destructive"
								title={m.pipelineRuleForm_removeAction()}
								onclick={() => removeAction(i)}
								disabled={actions.length === 1}
							>
								<Trash2Icon />
							</Button>
						</div>
						{#if action.kind === 'ParseJson'}
							<div class="flex items-center gap-2">
								<Input bind:value={action.keyPrefix} placeholder={m.pipelineRuleForm_keyPrefixPlaceholder()} class="flex-1 font-mono text-xs" />
								<Input
									type="number"
									min={1}
									max={10}
									bind:value={action.maxDepth}
									placeholder={m.pipelineRuleForm_maxDepthPlaceholder()}
									title={m.pipelineRuleForm_maxDepthPlaceholder()}
									class="w-24 text-xs"
								/>
								<Input
									type="number"
									min={1}
									max={500}
									bind:value={action.maxKeys}
									placeholder={m.pipelineRuleForm_maxKeysPlaceholder()}
									title={m.pipelineRuleForm_maxKeysPlaceholder()}
									class="w-24 text-xs"
								/>
							</div>
							<span class="text-muted-foreground text-xs">{m.pipelineRuleForm_parseJsonHint()}</span>
						{:else if action.kind === 'GeoIp'}
							<Input bind:value={action.keyPrefix} placeholder={m.pipelineRuleForm_geoIpKeyPrefixPlaceholder()} class="font-mono text-xs" />
							<span class="text-muted-foreground text-xs">{m.pipelineRuleForm_geoIpHint()}</span>
							{#if geoIpStatus?.databases.length === 0}
								<div class="text-warning bg-warning/10 flex items-center gap-1.5 rounded-md px-2 py-1.5 text-xs">
									<TriangleAlertIcon class="size-3.5 shrink-0" />
									{m.pipelineRuleForm_geoIpNoDatabase()}
								</div>
							{/if}
						{:else}
							<Input
								bind:value={action.pattern}
								placeholder={action.kind === 'ExtractRegex' ? m.pipelineRuleForm_patternExtractPlaceholder() : m.pipelineRuleForm_patternRedactPlaceholder()}
								class="font-mono text-xs"
							/>
							{#if action.kind === 'ExtractRegex'}
								<span class="text-muted-foreground text-xs">{m.pipelineRuleForm_extractHint()}</span>
							{:else}
								<Input bind:value={action.replacement} placeholder={m.pipelineRuleForm_replacementPlaceholder()} class="font-mono text-xs" />
							{/if}
						{/if}
					</div>
				{/each}
			</div>

			<div class="flex items-center gap-2">
				<Switch bind:checked={enabled} />
				<span class="text-xs">{m.pipelineRuleForm_enabledLabel()}</span>
			</div>

			<div class="flex flex-wrap items-center gap-2 border-t pt-3">
				<Button variant="outline" size="sm" onclick={handlePreview} disabled={previewing || !actions.some(isActionComplete)}>
					{#if previewing}
						<Spinner class="size-3.5" />
					{/if}
					{m.pipelineRuleForm_previewButton()}
				</Button>
				{#if previewResult}
					{#if previewResult.sampledCount === 0}
						<Badge variant="outline">{m.pipelineRuleForm_previewNoMatches()}</Badge>
					{:else}
						<Badge variant={previewResult.changedCount > 0 ? 'warning' : 'outline'}>
							{m.pipelineRuleForm_previewSummary({ changed: previewResult.changedCount, sampled: previewResult.sampledCount })}
						</Badge>
					{/if}
				{:else if previewError}
					<span class="text-destructive text-xs">{previewError}</span>
				{/if}
			</div>

			{#if previewResult && previewResult.matches.length > 0}
				<div class="flex max-h-64 flex-col gap-2 overflow-y-auto rounded-md border p-2">
					{#each previewResult.matches as match (match.eventId)}
						<div class="flex flex-col gap-1 rounded-md p-1.5 text-xs {match.changed ? 'bg-warning/10' : ''}">
							<div class="flex items-center gap-2">
								<span class="text-muted-foreground">{match.serviceName}</span>
								{#if match.changed}
									<Badge variant="warning">{m.pipelineRuleForm_previewChangedBadge()}</Badge>
								{:else}
									<Badge variant="outline">{m.pipelineRuleForm_previewUnchangedBadge()}</Badge>
								{/if}
							</div>
							<div class="flex flex-col gap-0.5 font-mono">
								<span class="text-muted-foreground">{m.pipelineRuleForm_previewBeforeLabel()}: <span class="text-foreground">{match.beforeBody}</span></span>
								{#if match.afterBody !== match.beforeBody}
									<span class="text-muted-foreground">{m.pipelineRuleForm_previewAfterLabel()}: <span class="text-warning">{match.afterBody}</span></span>
								{/if}
								{#each changedAttributes(match) as [key, value] (key)}
									<span class="text-muted-foreground">{key}: <span class="text-warning">{value}</span></span>
								{/each}
							</div>
						</div>
					{/each}
				</div>
			{/if}

			{#if pipelineRules.saveError}
				<p class="text-destructive text-xs">{pipelineRules.saveError}</p>
			{/if}
		</div>

		<Dialog.Footer>
			<Button variant="outline" size="sm" onclick={() => pipelineRules.closeForm()}>{m.pipelineRuleForm_cancel()}</Button>
			<Button size="sm" onclick={handleSave} disabled={!canSave || pipelineRules.saving}>
				{#if pipelineRules.saving}
					<Spinner class="size-3.5" />
				{/if}
				{isEdit ? m.pipelineRuleForm_saveChanges() : m.pipelineRuleForm_createRule()}
			</Button>
		</Dialog.Footer>
	</Dialog.Content>
</Dialog.Root>
