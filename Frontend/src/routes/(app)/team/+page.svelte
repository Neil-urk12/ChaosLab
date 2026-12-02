<script lang="ts">
	import { invalidateAll } from '$app/navigation';
	import type { UserRow } from '$lib/api';
	import { confirmAction } from '$lib/components/ConfirmDialog.svelte';
	import PasswordField from '$lib/components/PasswordField.svelte';
	import { initials } from '$lib/format';
	import { send } from '$lib/problem';

	let { data } = $props();

	const isSuperAdmin = $derived(data.me.roles.includes('SuperAdmin'));
	const blank = { firstName: '', lastName: '', username: '', email: '', password: '' };
	let form = $state({ ...blank });
	let submitting = $state(false);
	let error = $state<string | null>(null);
	let created = $state<string | null>(null);
	let dialog = $state<HTMLDialogElement>();

	function openCreate() {
		form = { ...blank };
		error = created = null;
		dialog?.showModal();
	}

	const inputClass =
		'block h-10 w-full rounded-md border border-line bg-panel px-3 text-[13px] text-slate-100 placeholder:text-slate-500 focus:border-accent focus:ring-1 focus:ring-accent';
	const labelClass = 'mb-2 block text-xs font-medium text-slate-200';
	const button = 'flex h-9 items-center rounded-md px-4 text-[13px] font-semibold disabled:opacity-60';
	const day = (iso: string) => new Date(iso).toLocaleDateString(undefined, { month: 'short', day: 'numeric', year: 'numeric' });

	async function onsubmit(event: SubmitEvent) {
		event.preventDefault();
		if (submitting) return;
		submitting = true;
		error = created = null;
		error = await send('/api/users', 'POST', form);
		// Closed mid-request (Esc or Cancel): reopen so the refusal is seen, with the input kept.
		if (error && !dialog?.open) dialog?.showModal();
		if (!error) {
			created = form.username.trim();
			dialog?.close();
			await invalidateAll();
		}
		submitting = false;
	}

	// Account actions
	let listError = $state<string | null>(null);
	let busy = $state(false);
	let menuFor = $state<string | null>(null);
	async function run(url: string, method: string, body?: unknown) {
		menuFor = created = null;
		busy = true;
		listError = await send(url, method, body);
		// Reload on failure too, so the list shows what is actually stored.
		await invalidateAll();
		busy = false;
		return !listError;
	}
	async function setDisabled(u: UserRow, disabled: boolean) {
		const body = 'They are signed out, and projects where they could see the simulator token get a new one. APIs using the old token stop reaching the simulator until they are updated.';
		if (disabled && !(await confirmAction(`Disable ${u.displayName}?`, body, 'Disable account'))) return;
		run(`/api/users/${u.id}/disabled`, 'PUT', { disabled });
	}
	async function remove(u: UserRow) {
		if (await confirmAction(`Delete ${u.displayName}?`, "They are signed out and removed from every project. This can't be undone.", 'Delete account'))
			run(`/api/users/${u.id}`, 'DELETE');
	}

	// Side panel: edit details or reset the password of one account.
	let panel = $state<{ mode: 'edit' | 'reset'; user: UserRow } | null>(null);
	let edit = $state({ firstName: '', lastName: '', email: '' });
	let newPassword = $state('');
	// Shown inside the panel: below xl the panel sits under the table, out of sight of the list's error.
	let panelError = $state<string | null>(null);
	function open(mode: 'edit' | 'reset', u: UserRow) {
		menuFor = null;
		listError = panelError = created = null;
		panel = { mode, user: u };
		edit = { firstName: u.firstName, lastName: u.lastName, email: u.email ?? '' };
		newPassword = '';
	}
	async function savePanel(event: SubmitEvent) {
		event.preventDefault();
		if (!panel || busy) return;
		busy = true;
		panelError = panel.mode === 'edit'
			? await send(`/api/users/${panel.user.id}`, 'PATCH', edit)
			: await send(`/api/users/${panel.user.id}/password`, 'POST', { password: newPassword });
		await invalidateAll();
		busy = false;
		if (!panelError) panel = null;
	}
</script>

<svelte:window onclick={(e) => menuFor && !(e.target as Element).closest('[data-user-menu]') && (menuFor = null)} onkeydown={(e) => e.key === 'Escape' && (menuFor = null)} />

<svelte:head>
	<title>Team · ChaosAPI Lab</title>
</svelte:head>

{#snippet status(u: UserRow)}
	{#if u.isSuperAdmin}
		<span class="rounded bg-accent-tint px-2 py-0.5 text-[11px] font-semibold text-accent-ink">SuperAdmin</span>
	{:else if u.disabled}
		<span class="rounded bg-danger-panel px-2 py-0.5 text-[11px] font-semibold text-rose-300">Disabled</span>
	{:else if u.mustChangePassword}
		<span class="rounded bg-amber-500/10 px-2 py-0.5 text-[11px] font-semibold text-amber-300">Password change pending</span>
	{:else}
		<span class="text-[11px] text-slate-400">Active</span>
	{/if}
{/snippet}

<div class="flex flex-wrap items-end justify-between gap-6">
	<div>
		<p class="text-[10px] font-semibold tracking-wide text-slate-400 uppercase">Manage / Team</p>
		<h1 class="mt-2 text-3xl font-bold tracking-tight">Team</h1>
		<p class="mt-2 text-sm text-slate-400">
			{isSuperAdmin
				? "Accounts on this instance. A project owner adds people to a project from the project's Team tab."
				: "Only the SuperAdmin can manage accounts. To add someone to a project, open the project's Team tab."}
		</p>
	</div>
	{#if isSuperAdmin}
		<button
			type="button"
			onclick={openCreate}
			disabled={submitting}
			class="flex h-9 items-center gap-2 rounded-md bg-accent px-4 text-[13px] font-semibold text-on-accent hover:bg-accent-hover disabled:opacity-60"
		>
			<svg viewBox="0 0 24 24" class="size-4" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true"><path d="M12 5v14M5 12h14" /></svg>
			New account
		</button>
	{/if}
</div>

{#if isSuperAdmin}
	{#if created}
		<p role="status" class="mt-4 rounded-md border border-line px-4 py-2 text-[13px] text-emerald-400">
			Created {created}. They'll be asked to choose a new password when they sign in.
		</p>
	{/if}
	{#if listError}
		<p role="alert" class="mt-4 rounded-md border border-danger-line bg-danger-panel px-4 py-2 text-[13px] text-rose-300">{listError}</p>
	{/if}

	<div class="mt-6 grid items-start gap-6 {panel ? 'xl:grid-cols-[minmax(0,1fr)_26rem]' : ''}">
		<section aria-labelledby="accounts-heading" class="rounded-lg border border-line">
			<div class="border-b border-line-faint px-5 py-4">
				<h2 id="accounts-heading" class="font-semibold">Accounts</h2>
				<p class="mt-1 text-xs text-slate-400">{data.users.length} account{data.users.length === 1 ? '' : 's'}</p>
			</div>
			<div class="overflow-x-auto">
				<table class="w-full min-w-[36rem] text-left text-[13px]">
					<thead class="border-b border-line-faint text-[10px] tracking-wider text-slate-500 uppercase">
						<tr><th class="px-5 py-3 font-semibold">Account</th><th class="px-5 py-3 font-semibold">Status</th><th class="px-5 py-3 font-semibold">Created</th><th class="w-12"><span class="sr-only">Actions</span></th></tr>
					</thead>
					<tbody>
						{#each data.users as u (u.id)}
							<tr class="border-b border-line-faint last:border-0 hover:bg-panel">
								<td class="px-5 py-3">
									<div class="flex items-center gap-3">
										<span class="grid size-8 shrink-0 place-items-center rounded-full bg-field text-[10px] font-semibold text-slate-300" aria-hidden="true">{initials(u.displayName)}</span>
										<div class="min-w-0">
											<p class={u.disabled ? 'text-slate-400' : 'text-slate-100'}>{u.displayName}</p>
											<p class="truncate text-[11px] text-slate-500">{u.userName}{u.email ? ` · ${u.email}` : ''}</p>
										</div>
									</div>
								</td>
								<td class="px-5 py-3">{@render status(u)}</td>
								<td class="px-5 py-3 text-slate-300">{day(u.createdAt)}</td>
								<td class="relative px-3 py-3 text-right">
									<div data-user-menu>
										<button type="button" onclick={() => (menuFor = menuFor === u.id ? null : u.id)} aria-label="Actions for {u.displayName}" aria-expanded={menuFor === u.id} class="rounded px-2 text-slate-400 hover:text-slate-100">•••</button>
										{#if menuFor === u.id}
											<div role="menu" class="absolute top-full right-3 z-10 w-52 rounded-md border border-line bg-panel py-1 text-left shadow-lg">
												<button type="button" role="menuitem" onclick={() => open('edit', u)} class="block w-full px-4 py-2 text-left text-slate-200 hover:bg-field">Edit details…</button>
												{#if !u.isSuperAdmin}
													<button type="button" role="menuitem" onclick={() => open('reset', u)} class="block w-full px-4 py-2 text-left text-slate-200 hover:bg-field">Reset password…</button>
													<button type="button" role="menuitem" disabled={busy} onclick={() => setDisabled(u, !u.disabled)} class="block w-full px-4 py-2 text-left text-slate-200 hover:bg-field">{u.disabled ? 'Enable account' : 'Disable account'}</button>
													<button type="button" role="menuitem" disabled={busy} onclick={() => remove(u)} class="block w-full px-4 py-2 text-left text-rose-300 hover:bg-field">Delete account</button>
												{/if}
											</div>
										{/if}
									</div>
								</td>
							</tr>
						{/each}
					</tbody>
				</table>
			</div>
		</section>

		{#if panel}
			<aside aria-label={panel.mode === 'edit' ? 'Edit account' : 'Reset password'} class="rounded-lg border border-line">
				<div class="flex items-start justify-between gap-4 border-b border-line-faint px-5 py-4">
					<div>
						<h2 class="font-semibold">{panel.mode === 'edit' ? 'Edit account' : 'Reset password'}</h2>
						<p class="mt-1 text-xs text-slate-400">
							{panel.mode === 'edit'
								? `${panel.user.userName}. The username can't be changed.`
								: `${panel.user.displayName} is signed out everywhere and must choose a new password at next sign-in.`}
						</p>
					</div>
					<button type="button" onclick={() => (panel = null)} aria-label="Close panel" class="text-slate-400 hover:text-slate-100">✕</button>
				</div>
				<form onsubmit={savePanel} class="space-y-5 px-5 py-5">
					{#if panel.mode === 'edit'}
						<div class="grid grid-cols-1 gap-5 sm:grid-cols-2">
							<div>
								<label for="edit-first-name" class={labelClass}>First name</label>
								<input id="edit-first-name" required maxlength="100" autocomplete="off" bind:value={edit.firstName} class={inputClass} />
							</div>
							<div>
								<label for="edit-last-name" class={labelClass}>Last name</label>
								<input id="edit-last-name" required maxlength="100" autocomplete="off" bind:value={edit.lastName} class={inputClass} />
							</div>
						</div>
						<div>
							<label for="edit-email" class={labelClass}>Email</label>
							<input id="edit-email" type="email" required maxlength="256" autocomplete="off" bind:value={edit.email} class={inputClass} />
						</div>
					{:else}
						<PasswordField id="reset-password" label="New temporary password" placeholder="Share this with the person securely" autocomplete="new-password" bind:value={newPassword} />
						<p class="text-xs text-slate-400">Use at least 6 characters, including uppercase, lowercase, a number, and a symbol.</p>
					{/if}
					{#if panelError}<p role="alert" class="text-sm text-rose-400">{panelError}</p>{/if}
					<div class="flex justify-end gap-3">
						<button type="button" onclick={() => (panel = null)} class="{button} border border-line-strong text-slate-200 hover:bg-panel">Cancel</button>
						<button type="submit" disabled={busy} class="{button} bg-accent text-on-accent hover:bg-accent-hover">
							{panel.mode === 'edit' ? 'Save changes' : 'Reset password'}
						</button>
					</div>
				</form>
			</aside>
		{/if}
	</div>

	<dialog
		bind:this={dialog}
		aria-labelledby="new-account-title"
		class="m-auto w-full max-w-lg rounded-lg border border-line bg-canvas p-6 text-slate-100 backdrop:bg-black/60"
	>
		<h2 id="new-account-title" class="text-lg font-semibold">New account</h2>
		<p class="mt-1 text-xs text-slate-400">The person must change the temporary password the first time they sign in.</p>
		<form {onsubmit} class="mt-6 space-y-5">
			<div class="grid grid-cols-1 gap-5 sm:grid-cols-2">
				<div>
					<label for="first-name" class={labelClass}>First name</label>
					<input id="first-name" required maxlength="100" autocomplete="off" bind:value={form.firstName} class={inputClass} />
				</div>
				<div>
					<label for="last-name" class={labelClass}>Last name</label>
					<input id="last-name" required maxlength="100" autocomplete="off" bind:value={form.lastName} class={inputClass} />
				</div>
			</div>
			<div>
				<label for="username" class={labelClass}>Username</label>
				<input id="username" required maxlength="256" autocomplete="off" bind:value={form.username} class={inputClass} />
			</div>
			<div>
				<label for="email" class={labelClass}>Email</label>
				<input id="email" type="email" required maxlength="256" autocomplete="off" bind:value={form.email} class={inputClass} />
			</div>
			<PasswordField
				id="temporary-password"
				label="Temporary password"
				placeholder="Share this with the person securely"
				autocomplete="new-password"
				bind:value={form.password}
			/>
			<p class="text-xs text-slate-400">Use at least 6 characters, including uppercase, lowercase, a number, and a symbol.</p>

			{#if error}<p class="text-sm text-rose-400" role="alert">{error}</p>{/if}

			<div class="flex justify-end gap-3">
				<button type="button" onclick={() => dialog?.close()} class="{button} border border-line-strong text-slate-200 hover:bg-field">Cancel</button>
				<button type="submit" disabled={submitting} class="{button} bg-accent text-on-accent hover:bg-accent-hover">
					{submitting ? 'Creating account…' : 'Create account'}
				</button>
			</div>
		</form>
	</dialog>
{/if}
