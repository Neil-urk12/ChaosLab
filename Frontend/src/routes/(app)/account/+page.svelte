<script lang="ts">
	import ChangePasswordForm from '$lib/components/ChangePasswordForm.svelte';

	let { data } = $props();

	let saved = $state(false);
</script>

<svelte:head>
	<title>Account · ChaosAPI Lab</title>
</svelte:head>

<h1 class="text-3xl font-bold tracking-tight">Account</h1>
<p class="mt-2 text-sm text-slate-400">
	Signed in as {data.me.displayName} ({data.me.userName}).
</p>

<section aria-labelledby="password-heading" class="mt-6 max-w-md rounded-lg border border-line">
	<div class="border-b border-line-faint px-5 py-4">
		<h2 id="password-heading" class="font-semibold">Change password</h2>
		<p class="mt-1 text-xs text-slate-400">
			Use at least 6 characters, including uppercase, lowercase, a number, and a symbol. You stay signed in here, and are
			signed out in other browsers and the mobile app.
		</p>
	</div>
	<!-- A new attempt clears the message about the last one. -->
	<div class="px-5 py-5" onsubmitcapture={() => (saved = false)}>
		<ChangePasswordForm onsaved={() => (saved = true)}>Change password</ChangePasswordForm>
		{#if saved}
			<p role="status" class="mt-4 text-[13px] text-emerald-400">Password changed.</p>
		{/if}
	</div>
</section>
