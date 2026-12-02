<script lang="ts">
	import { invalidateAll } from '$app/navigation';
	import { confirmAction } from '$lib/components/ConfirmDialog.svelte';
	import SecretInput from '$lib/components/SecretInput.svelte';
	import { send } from '$lib/problem';

	// One optional extra of a stored credential for Authentication Expiry: an expired one, or one without access.
	let {
		url,
		title,
		help,
		hint,
		username: savedUsername,
		needsUsername,
		canEdit
	}: { url: string; title: string; help: string; hint: string | null; username: string | null; needsUsername: boolean; canEdit: boolean } = $props();

	let editing = $state(false);
	let secret = $state('');
	let username = $state('');
	let busy = $state(false);
	let error = $state('');

	async function act(method: 'PUT' | 'DELETE') {
		busy = true;
		error = (await send(url, method, method === 'PUT' ? { secret, username: username || null } : undefined)) ?? '';
		if (!error) {
			editing = false;
			secret = '';
			await invalidateAll();
		}
		busy = false;
	}
	async function remove() {
		if (await confirmAction(`Remove the ${title.toLowerCase()}?`, `It can't be recovered; adding it back means pasting it again. ${help}`, 'Remove'))
			await act('DELETE');
	}
	const id = $derived(url.replace(/\W/g, '-'));
</script>

<div class="space-y-2">
	<div class="flex flex-wrap items-center justify-between gap-3">
		<div>
			<p class="text-[13px]">{title}</p>
			<p class="mt-1 text-[11px] text-slate-500">{help}</p>
		</div>
		{#if hint && !editing}
			<div class="flex items-center gap-4 text-[13px]">
				<span class="font-mono text-slate-200">{savedUsername ? `${savedUsername} · ` : ''}{'•'.repeat(12)}{hint}</span>
				{#if canEdit}
					<button type="button" onclick={() => ((username = savedUsername ?? ''), (editing = true))} class="text-accent-ink hover:text-accent-ink-strong">Replace</button>
					<button type="button" onclick={remove} disabled={busy} class="text-accent-ink hover:text-accent-ink-strong">Remove</button>
				{/if}
			</div>
		{:else if !editing}
			{#if canEdit}
				<button type="button" onclick={() => (editing = true)} class="h-8 rounded-md border border-line-strong px-3 text-[13px] hover:bg-line-faint">+ Add</button>
			{:else}
				<span class="text-[13px] text-slate-500">Not set</span>
			{/if}
		{/if}
	</div>
	{#if editing}
		<form class="flex flex-wrap items-end gap-3" onsubmit={(e) => (e.preventDefault(), act('PUT'))}>
			{#if needsUsername}
				<label class="block text-xs text-slate-400">Username
					<input bind:value={username} required autocomplete="off" class="auth-input mt-2" />
				</label>
			{/if}
			<div class="min-w-60 flex-1 text-xs text-slate-400">
				<label for="extra-{id}" class="block">{needsUsername ? 'Password' : 'Secret'}</label>
				<SecretInput
					id="extra-{id}"
					bind:value={secret}
					label="{title.toLowerCase()} {needsUsername ? 'password' : 'secret'}"
					inputClass="font-mono"
					class="mt-2"
				/>
			</div>
			<button type="button" onclick={() => ((editing = false), (error = ''))} class="h-9 text-[13px] text-slate-400 hover:text-slate-100">Cancel</button>
			<button type="submit" disabled={busy} class="h-9 rounded-md bg-accent px-4 text-[13px] font-semibold text-on-accent hover:bg-accent-hover disabled:opacity-60">Save</button>
		</form>
	{/if}
	{#if error}<p class="text-[13px] text-rose-300" role="alert">{error}</p>{/if}
</div>
