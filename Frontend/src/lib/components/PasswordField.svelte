<script lang="ts">
	import SecretInput from './SecretInput.svelte';

	let {
		id,
		label,
		placeholder,
		autocomplete,
		value = $bindable('')
	}: {
		id: string;
		label: string;
		placeholder: string;
		autocomplete: 'current-password' | 'new-password';
		value?: string;
	} = $props();
</script>

<label for={id} class="mb-2 block text-xs font-medium text-slate-200">{label}</label>
<SecretInput {id} {placeholder} {autocomplete} label="password" bind:value />
