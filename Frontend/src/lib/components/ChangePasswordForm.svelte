<script lang="ts">
	import PasswordField from "$lib/components/PasswordField.svelte";
	import { goto } from "$app/navigation";
	import type { Snippet } from "svelte";

	// Shared by the required password change and the Account page. `children` is the button's label.
	let { onsaved, children }: { onsaved: () => unknown; children: Snippet } = $props();

	let currentPassword = $state("");
	let password = $state("");
	let confirm = $state("");
	let submitted = $state(false);
	let isSubmitting = $state(false);
	let errors = $state<string[]>([]);

	let mismatch = $derived(submitted && confirm !== password);

	async function onsubmit(event: SubmitEvent) {
		event.preventDefault();
		submitted = true;
		errors = [];
		if (confirm !== password) return;
		isSubmitting = true;

		try {
			const res = await fetch("/api/auth/change-password", {
				method: "POST",
				headers: { "Content-Type": "application/json" },
				body: JSON.stringify({ currentPassword, newPassword: password }),
			});
			if (res.status === 401 || res.status === 403) {
				await goto("/login");
				return;
			}
			if (res.status === 400) {
				const problem = await res.json();
				errors = Object.values(problem.errors ?? {}).flat() as string[];
				return;
			}
			if (!res.ok) throw new Error(`Password change failed with ${res.status}`);
			currentPassword = password = confirm = "";
			submitted = false;
			await onsaved();
		} catch {
			errors = ["Saving failed. Check that the server is running and try again."];
		} finally {
			isSubmitting = false;
		}
	}
</script>

<form {onsubmit} class="space-y-5">
	<PasswordField
		id="current-password"
		label="Current password"
		placeholder="Enter your current password"
		autocomplete="current-password"
		bind:value={currentPassword}
	/>

	<PasswordField
		id="new-password"
		label="New password"
		placeholder="Enter a new password"
		autocomplete="new-password"
		bind:value={password}
	/>

	<div>
		<PasswordField
			id="confirm-password"
			label="Confirm password"
			placeholder="Re-enter your password"
			autocomplete="new-password"
			bind:value={confirm}
		/>
		{#if mismatch}
			<p class="mt-2 text-xs text-rose-400" role="alert">
				Passwords don't match. Re-enter the new password.
			</p>
		{/if}
	</div>

	{#if errors.length}
		<ul class="space-y-1 text-xs text-rose-400" role="alert">
			{#each errors as message}
				<li>{message}</li>
			{/each}
		</ul>
	{/if}

	<button type="submit" class="auth-submit mt-8" disabled={isSubmitting}>
		{#if isSubmitting}Saving…{:else}{@render children()}{/if}
	</button>
</form>
