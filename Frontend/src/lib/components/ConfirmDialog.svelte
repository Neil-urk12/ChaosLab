<script module lang="ts">
	type Request = { title: string; body: string; action: string; resolve: (ok: boolean) => void };
	let request = $state<Request | null>(null);

	/** Asks in the shared dialog (mounted once in the (app) layout); resolves true only when the user confirms. */
	export function confirmAction(title: string, body: string, action: string): Promise<boolean> {
		request?.resolve(false);
		return new Promise((resolve) => (request = { title, body, action, resolve }));
	}
</script>

<script lang="ts">
	let dialog: HTMLDialogElement;

	$effect(() => {
		if (request && !dialog.open) {
			dialog.returnValue = '';
			dialog.showModal();
		}
	});

	// Fires for both buttons (form method="dialog") and Escape, so every way out answers the promise.
	function onclose() {
		request?.resolve(dialog.returnValue === 'confirm');
		request = null;
	}
</script>

<dialog
	bind:this={dialog}
	{onclose}
	aria-labelledby="confirm-title"
	aria-describedby="confirm-body"
	class="m-auto w-full max-w-md rounded-lg border border-line bg-canvas p-6 text-slate-100 backdrop:bg-black/60"
>
	{#if request}
		<h2 id="confirm-title" class="text-lg font-semibold">{request.title}</h2>
		<p id="confirm-body" class="mt-2 text-[13px] text-slate-400">{request.body}</p>
		<form method="dialog" class="mt-6 flex justify-end gap-3">
			<!-- svelte-ignore a11y_autofocus -->
			<button value="cancel" autofocus class="h-9 rounded-md border border-line-strong px-4 text-[13px] hover:bg-field">Go back</button>
			<button value="confirm" class="h-9 rounded-md border border-rose-500/40 bg-rose-500/10 px-4 text-[13px] font-semibold text-rose-300 hover:bg-rose-500/20">{request.action}</button>
		</form>
	{/if}
</dialog>
