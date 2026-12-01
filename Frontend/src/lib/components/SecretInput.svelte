<script lang="ts">
	let {
		id,
		value = $bindable(''),
		placeholder = '',
		autocomplete = 'new-password',
		disabled = false,
		required = true,
		label = 'value',
		inputClass = '',
		class: wrapperClass = ''
	}: {
		id: string;
		value?: string;
		placeholder?: string;
		autocomplete?: 'current-password' | 'new-password' | 'off';
		disabled?: boolean;
		required?: boolean;
		label?: string;
		inputClass?: string;
		class?: string;
	} = $props();

	let visible = $state(false);
</script>

<div class="relative {wrapperClass}">
	<input
		{id}
		type={visible ? 'text' : 'password'}
		placeholder={placeholder || undefined}
		{autocomplete}
		{disabled}
		{required}
		bind:value
		class="auth-input pr-11 {inputClass}"
	/>
	<button
		type="button"
		onclick={() => (visible = !visible)}
		{disabled}
		aria-label={visible ? `Hide ${label}` : `Show ${label}`}
		aria-pressed={visible}
		class="absolute inset-y-0 right-0 flex w-11 items-center justify-center rounded-r-md text-slate-500 hover:text-slate-300 focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-accent disabled:pointer-events-none disabled:opacity-50"
	>
		<svg viewBox="0 0 24 24" class="size-4" fill="none" stroke="currentColor" stroke-width="1.8" aria-hidden="true">
			<path d="M2 12s3.6-7 10-7 10 7 10 7-3.6 7-10 7S2 12 2 12Z" />
			<circle cx="12" cy="12" r="3" />
			{#if visible}<path d="M4 4l16 16" />{/if}
		</svg>
	</button>
</div>
