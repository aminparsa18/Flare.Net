<script lang="ts">
	// Admin-only section of /auth (ADR-0292): which SSO group gets which role, on the whole
	// instance or in one project. A rule can't be edited, only deleted and added again.
	import { onMount } from 'svelte';
	import * as Card from '#lib/components/ui/card/index.ts';
	import * as Table from '#lib/components/ui/table/index.ts';
	import * as Select from '#lib/components/ui/select/index.ts';
	import { Button } from '#lib/components/ui/button/index.ts';
	import { Input } from '#lib/components/ui/input/index.ts';
	import { Spinner } from '#lib/components/ui/spinner/index.ts';
	import { Alert, AlertDescription } from '#lib/components/ui/alert/index.ts';
	import {
		createSsoGroupMapping,
		deleteSsoGroupMapping,
		listSsoGroupMappings,
		type SsoGroupMapping,
		type SsoGroupProvider
	} from '#lib/sso-group-mappings-api.ts';
	import { listProjects, type Project } from '#lib/projects-api.ts';
	import type { UserRole } from '#lib/auth-api.ts';
	import Trash2Icon from '@lucide/svelte/icons/trash-2';
	import * as m from '#lib/paraglide/messages.js';

	const ROLES: UserRole[] = ['Viewer', 'Member', 'Admin'];
	const PROVIDERS: SsoGroupProvider[] = ['Entra', 'ActiveDirectory', 'Oidc', 'ReverseProxy'];

	let mappings = $state.raw<SsoGroupMapping[]>([]);
	let projects = $state.raw<Project[]>([]);
	let loading = $state(true);
	let saving = $state(false);
	let error = $state<string | null>(null);

	let provider = $state<SsoGroupProvider>('Oidc');
	let groupName = $state('');
	let projectId = $state('');
	let role = $state<UserRole>('Member');

	// Only an instance-wide rule makes sign-in manage the account's own role, so warn before the first one.
	const startsManagingRole = $derived(projectId === '' && !mappings.some((x) => x.provider === provider && !x.projectId));

	function providerLabel(p: SsoGroupProvider): string {
		if (p === 'Entra') return m.entraSecurityForm_title();
		if (p === 'ActiveDirectory') return m.ldapSecurityForm_title();
		if (p === 'Oidc') return m.oidcSecurityForm_title();
		return m.proxyAuthSecurityForm_title();
	}

	function groupPlaceholder(p: SsoGroupProvider): string {
		if (p === 'Entra') return m.ssoGroups_groupPlaceholderEntra();
		if (p === 'ActiveDirectory') return 'CN=payments,OU=Groups,DC=corp,DC=example,DC=com';
		return 'payments-team';
	}

	function roleLabel(r: UserRole): string {
		return r === 'Admin' ? m.userRole_admin() : r === 'Member' ? m.userRole_member() : m.userRole_viewer();
	}

	function scopeLabel(id: string | null): string {
		return id ? (projects.find((p) => p.id === id)?.name ?? id) : m.ssoGroups_wholeInstance();
	}

	async function guard(action: () => Promise<void>): Promise<void> {
		error = null;
		try {
			await action();
		} catch (err) {
			error = err instanceof Error ? err.message : String(err);
		}
	}

	async function handleAdd(event: SubmitEvent): Promise<void> {
		event.preventDefault();
		saving = true;
		await guard(async () => {
			await createSsoGroupMapping({ provider, groupName: groupName.trim(), projectId: projectId || null, role });
			groupName = '';
			mappings = await listSsoGroupMappings();
		});
		saving = false;
	}

	async function handleDelete(mapping: SsoGroupMapping): Promise<void> {
		if (!confirm(m.ssoGroups_confirmDelete({ group: mapping.groupName }))) return;
		await guard(async () => {
			await deleteSsoGroupMapping(mapping.id);
			mappings = await listSsoGroupMappings();
		});
	}

	onMount(async () => {
		await guard(async () => {
			[mappings, projects] = await Promise.all([listSsoGroupMappings(), listProjects()]);
		});
		loading = false;
	});
</script>

<Card.Root class="shrink-0">
	<Card.Header>
		<Card.Title>{m.ssoGroups_title()}</Card.Title>
		<Card.Description>{m.ssoGroups_description()}</Card.Description>
	</Card.Header>
	<Card.Content class="space-y-4">
		{#if error}
			<Alert variant="destructive">
				<AlertDescription>{error}</AlertDescription>
			</Alert>
		{/if}

		<form class="flex flex-wrap items-center gap-2" onsubmit={handleAdd}>
			<Select.Root type="single" value={provider} onValueChange={(v) => v && (provider = v as SsoGroupProvider)}>
				<Select.Trigger class="w-52" aria-label={m.ssoGroups_colMethod()}>{providerLabel(provider)}</Select.Trigger>
				<Select.Content>
					{#each PROVIDERS as p (p)}
						<Select.Item value={p} label={providerLabel(p)} />
					{/each}
				</Select.Content>
			</Select.Root>
			<Input
				bind:value={groupName}
				required
				maxlength={512}
				placeholder={groupPlaceholder(provider)}
				aria-label={m.ssoGroups_colGroup()}
				class="min-w-56 flex-1"
			/>
			<Select.Root type="single" value={projectId} onValueChange={(v) => (projectId = v ?? '')}>
				<Select.Trigger class="w-44" aria-label={m.ssoGroups_colScope()}>{scopeLabel(projectId || null)}</Select.Trigger>
				<Select.Content>
					<Select.Item value="" label={m.ssoGroups_wholeInstance()} />
					{#each projects as p (p.id)}
						<Select.Item value={p.id} label={p.name} />
					{/each}
				</Select.Content>
			</Select.Root>
			<Select.Root type="single" value={role} onValueChange={(v) => v && (role = v as UserRole)}>
				<Select.Trigger class="w-28" aria-label={m.userTable_colRole()}>{roleLabel(role)}</Select.Trigger>
				<Select.Content>
					{#each ROLES as r (r)}
						<Select.Item value={r} label={roleLabel(r)} />
					{/each}
				</Select.Content>
			</Select.Root>
			<Button type="submit" size="sm" disabled={saving || loading || !groupName.trim()}>
				{#if saving}<Spinner class="size-4" />{/if}
				{m.ssoGroups_add()}
			</Button>
		</form>
		{#if startsManagingRole && !loading}
			<p class="text-muted-foreground text-xs">{m.ssoGroups_roleHint({ method: providerLabel(provider) })}</p>
		{/if}

		{#if loading}
			<Spinner />
		{:else if mappings.length === 0}
			<p class="text-muted-foreground text-sm">{m.ssoGroups_empty()}</p>
		{:else}
			<Table.Root>
				<Table.Header>
					<Table.Row>
						<Table.Head>{m.ssoGroups_colMethod()}</Table.Head>
						<Table.Head>{m.ssoGroups_colGroup()}</Table.Head>
						<Table.Head>{m.ssoGroups_colScope()}</Table.Head>
						<Table.Head>{m.userTable_colRole()}</Table.Head>
						<Table.Head class="text-right"></Table.Head>
					</Table.Row>
				</Table.Header>
				<Table.Body>
					{#each mappings as mapping (mapping.id)}
						<Table.Row>
							<Table.Cell>{providerLabel(mapping.provider)}</Table.Cell>
							<Table.Cell class="font-mono text-xs break-all whitespace-normal">{mapping.groupName}</Table.Cell>
							<Table.Cell>{scopeLabel(mapping.projectId)}</Table.Cell>
							<Table.Cell>{roleLabel(mapping.role)}</Table.Cell>
							<Table.Cell class="text-right">
								<Button
									variant="ghost"
									size="icon-sm"
									class="text-destructive hover:text-destructive"
									title={m.ssoGroups_delete()}
									onclick={() => handleDelete(mapping)}
								>
									<Trash2Icon />
								</Button>
							</Table.Cell>
						</Table.Row>
					{/each}
				</Table.Body>
			</Table.Root>
		{/if}
	</Card.Content>
</Card.Root>
