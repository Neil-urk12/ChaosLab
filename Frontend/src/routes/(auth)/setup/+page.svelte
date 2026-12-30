<script lang="ts">
	import { goto } from "$app/navigation";
	import ChangePasswordForm from "$lib/components/ChangePasswordForm.svelte";
</script>

<svelte:head><title>Change password · ChaosAPI Lab</title></svelte:head>

<h1 class="text-center text-xl font-bold tracking-tight">
	Secure your ChaosAPI Lab
</h1>
<p class="mt-3 text-center text-xs text-slate-400">
	Choose a new password before continuing to your account.
</p>

<div class="mt-10">
	<ChangePasswordForm onsaved={() => goto("/")}>
		Save password & continue
		<svg
			viewBox="0 0 24 24"
			class="size-4"
			fill="none"
			stroke="currentColor"
			stroke-width="2"
			aria-hidden="true"
		>
			<path d="M5 12h14M13 6l6 6-6 6" />
		</svg>
	</ChangePasswordForm>
</div>

<div
	class="mt-6 space-y-2 border-t border-line-faint pt-5 text-center text-[11px] text-slate-500"
>
	<p class="text-slate-400">Your administrator requires a password change.</p>
</div>
