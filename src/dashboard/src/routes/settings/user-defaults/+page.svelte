<script lang="ts">
	// Admin-set starting values for users without saved preferences (ADR-0291). An empty choice means
	// "no instance default", so the dashboard's built-in one applies.
	import { onMount } from 'svelte';
	import { Button } from '#lib/components/ui/button/index.ts';
	import { Spinner } from '#lib/components/ui/spinner/index.ts';
	import { clearUiDefaults, getUiDefaults, setUiDefaults, type UiDefaults, type UiDefaultsSetting } from '#lib/instance-defaults.ts';
	import { formatTimestamp } from '#lib/time/format.ts';
	import { timeZoneOptions } from '#lib/time/time-zone.ts';
	import * as m from '#lib/paraglide/messages.js';

	type Field = 'theme' | 'navLayout' | 'density' | 'contentWidth' | 'timeZone';
	const EMPTY: Record<Field, string> = { theme: '', navLayout: '', density: '', contentWidth: '', timeZone: '' };
	const FIELDS = Object.keys(EMPTY) as Field[];

	let saved = $state.raw<UiDefaultsSetting | null>(null);
	let form = $state<Record<Field, string>>({ ...EMPTY });
	let error = $state<string | null>(null);
	let busy = $state(false);

	const dirty = $derived(saved !== null && FIELDS.some((f) => form[f] !== (saved?.[f] ?? '')));

	const rows = $derived<{ field: Field; label: string; builtIn: string; options: { value: string; label: string }[] }[]>([
		{
			field: 'theme',
			label: m.settingsAppearance_themeHeading(),
			builtIn: m.nav_themeSystem(),
			options: [
				{ value: 'light', label: m.nav_themeLight() },
				{ value: 'dark', label: m.nav_themeDark() },
				{ value: 'system', label: m.nav_themeSystem() }
			]
		},
		{
			field: 'navLayout',
			label: m.settingsAppearance_navHeading(),
			builtIn: m.settingsAppearance_navTop(),
			options: [
				{ value: 'top', label: m.settingsAppearance_navTop() },
				{ value: 'sidebar', label: m.settingsAppearance_navSidebar() }
			]
		},
		{
			field: 'density',
			label: m.settingsAppearance_densityHeading(),
			builtIn: m.settingsAppearance_densityComfortable(),
			options: [
				{ value: 'comfortable', label: m.settingsAppearance_densityComfortable() },
				{ value: 'compact', label: m.settingsAppearance_densityCompact() }
			]
		},
		{
			field: 'contentWidth',
			label: m.settingsAppearance_contentWidthHeading(),
			builtIn: m.settingsAppearance_contentWidthFull(),
			options: [
				{ value: 'full', label: m.settingsAppearance_contentWidthFull() },
				{ value: 'centered', label: m.settingsAppearance_contentWidthCentered() }
			]
		},
		{
			field: 'timeZone',
			label: m.settingsRegional_timeZoneHeading(),
			builtIn: m.userDefaults_browserZone(),
			options: zoneOptions(saved?.timeZone)
		}
	]);

	/** Includes the saved zone even when this browser's tz data doesn't list it, so the select can show it. */
	function zoneOptions(current: string | null | undefined) {
		const zones = new Set(['UTC', ...timeZoneOptions()]);
		if (current && current !== 'local') zones.add(current);
		return [{ value: 'local', label: m.userDefaults_browserZone() }, ...[...zones].map((zone) => ({ value: zone, label: zone }))];
	}

	function show(setting: UiDefaultsSetting) {
		saved = setting;
		for (const f of FIELDS) form[f] = setting[f] ?? '';
	}

	async function run(action: () => Promise<UiDefaultsSetting>) {
		busy = true;
		try {
			show(await action());
			error = null;
		} catch (err) {
			error = err instanceof Error ? err.message : String(err);
		} finally {
			busy = false;
		}
	}

	const clear = () =>
		run(async () => {
			await clearUiDefaults();
			return {};
		});

	function save() {
		const defaults: UiDefaults = {};
		for (const f of FIELDS) if (form[f]) defaults[f] = form[f];
		return Object.keys(defaults).length ? run(() => setUiDefaults(defaults)) : clear();
	}

	onMount(() => void run(getUiDefaults));
</script>

<svelte:head>
	<title>{m.userDefaults_title()}</title>
</svelte:head>

<div class="flex max-w-3xl flex-col gap-4 p-4">
	<div>
		<h1 class="text-lg font-semibold">{m.userDefaults_heading()}</h1>
		<p class="text-muted-foreground text-sm">{m.userDefaults_intro()}</p>
	</div>

	{#if error}
		<p class="text-destructive text-sm" role="alert">{error}</p>
	{/if}

	{#if saved}
		<div class="flex flex-col gap-2">
			{#each rows as row (row.field)}
				<label class="flex items-center justify-between gap-4 rounded-lg border p-3 text-sm">
					<span class="font-medium">{row.label}</span>
					<select class="border-input bg-background h-9 max-w-xs rounded-md border px-3 text-sm" bind:value={form[row.field]} disabled={busy}>
						<option value="">{m.userDefaults_builtIn({ value: row.builtIn })}</option>
						{#each row.options as option (option.value)}
							<option value={option.value}>{option.label}</option>
						{/each}
					</select>
				</label>
			{/each}
		</div>
		<div class="flex items-center gap-2">
			<Button size="sm" disabled={busy || !dirty} onclick={() => void save()}>{m.userDefaults_save()}</Button>
			<Button size="sm" variant="outline" disabled={busy || !saved.updatedAt} onclick={() => void clear()}>{m.userDefaults_clear()}</Button>
			{#if saved.updatedAt}
				<span class="text-muted-foreground text-xs">
					{saved.updatedBy
						? m.userDefaults_updatedBy({ time: formatTimestamp(Date.parse(saved.updatedAt)), user: saved.updatedBy })
						: m.userDefaults_updated({ time: formatTimestamp(Date.parse(saved.updatedAt)) })}
				</span>
			{/if}
		</div>
	{:else if !error}
		<div class="flex h-32 items-center justify-center"><Spinner /></div>
	{/if}
</div>
