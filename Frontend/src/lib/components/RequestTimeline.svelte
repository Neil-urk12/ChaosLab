<script lang="ts">
	import type { ObservationDetail, RunTimeline, TimelineEvent } from '$lib/api';
	import { PLACEHOLDER } from '$lib/format';
	import { problemMessage } from '$lib/problem';
	import { describeEvent, observationEvidence, phaseLabel, preciseClock as clock } from '$lib/runs';

	// One scenario's requests in order (FeaturesFlow 2.21); each opens its stored evidence below the timeline.
	let { projectId, runId, timeline }: { projectId: string; runId: string; timeline: RunTimeline } = $props();

	// The request opened from the timeline, with its stored evidence once loaded. Hidden when another timeline is shown.
	let inspected = $state<{ event: TimelineEvent; detail: ObservationDetail | null; error: string | null } | null>(null);
	const inspecting = $derived(inspected && timeline.events.some((e) => e.id === inspected?.event.id) ? inspected : null);
	const evidence = $derived(inspecting?.detail ? observationEvidence(inspecting.detail.metadata) : null);

	async function inspect(e: TimelineEvent) {
		if (inspecting?.event.id === e.id) {
			inspected = null;
			return;
		}
		inspected = { event: e, detail: null, error: null };
		const res = await fetch(`/api/projects/${projectId}/runs/${runId}/observations/${e.id}`).catch(() => null);
		// A body cut off mid-read fails like an unreachable server, not with a panel stuck loading.
		const detail: ObservationDetail | null = res?.ok ? await res.json().catch(() => null) : null;
		const error = detail ? null : res && !res.ok ? await problemMessage(res) : 'Could not reach the server.';
		// A later click wins.
		if (inspected?.event.id === e.id) inspected = { event: e, detail, error };
	}
</script>

<!-- Headers and body of one answer, as stored: the runner keeps the first 16 KB of a body (RunExecutor.ReadBodyAsync). -->
{#snippet answer(title: string, headers: (readonly [string, string])[], body: string | null, totalBytes: number | null)}
	<h5 class="mt-4 text-[12px] font-semibold text-slate-300">{title}</h5>
	{#if headers.length}
		<dl class="mt-1 grid grid-cols-[minmax(8rem,auto)_1fr] gap-x-4 gap-y-0.5 font-mono text-[11px]">
			{#each headers as [name, value] (name)}
				<dt class="text-slate-500">{name}</dt>
				<dd class="break-all text-slate-300">{value}</dd>
			{/each}
		</dl>
	{/if}
	{#if body}
		<pre class="mt-2 max-h-72 overflow-auto rounded-md border border-line bg-field p-3 font-mono text-[11px] leading-5 break-all whitespace-pre-wrap text-slate-200">{body}</pre>
		{#if totalBytes != null && totalBytes > 16384}
			<p class="mt-1 text-[11px] text-slate-500">The first 16 KB of {totalBytes} bytes.</p>
		{/if}
	{:else}
		<p class="mt-1 text-[11px] text-slate-500">{headers.length ? 'No body recorded.' : 'Nothing recorded.'}</p>
	{/if}
{/snippet}

{#if timeline.events.length}
	<ol class="flex gap-6 overflow-x-auto px-5 py-5">
		{#each timeline.events as e, i (i)}
			{@const shown = describeEvent(e, timeline.httpMethod, timeline.path)}
			{@const phase = phaseLabel(timeline.events, i)}
			<li class="min-w-40 flex-1">
				<button
					type="button"
					onclick={() => inspect(e)}
					aria-expanded={inspecting?.event.id === e.id}
					aria-controls="timeline-event"
					class="-m-2 w-[calc(100%+1rem)] rounded-md p-2 text-left hover:bg-field focus-visible:outline-2 focus-visible:outline-accent {inspecting?.event.id === e.id ? 'bg-field' : ''}"
				>
					<span class="block size-3 rounded-full {shown.tone}" aria-hidden="true"></span>
					<span class="mt-3 block font-mono text-[11px] text-slate-500">{clock(e.startedAt)}</span>
					{#if phase}
						<span class="mt-1 block text-[11px] font-semibold uppercase tracking-wide {e.phase === 'fault' ? 'text-amber-300' : e.phase === 'recovery' ? 'text-emerald-300' : 'text-slate-400'}">{phase}</span>
					{/if}
					<span class="mt-1 block text-[13px] font-semibold">{shown.title}</span>
					<span class="mt-1 block text-[11px] text-slate-400">{shown.detail}</span>
				</button>
			</li>
		{/each}
		<li class="min-w-40 flex-1">
			<span class="block size-3 rounded-full {timeline.outcome === 'Passed' ? 'bg-emerald-400' : timeline.outcome === 'Degraded' ? 'bg-amber-400' : 'bg-rose-400'}" aria-hidden="true"></span>
			<p class="mt-3 font-mono text-[11px] text-slate-500">{timeline.completedAt ? clock(timeline.completedAt) : PLACEHOLDER}</p>
			<p class="mt-1 text-[13px] font-semibold">Scenario complete</p>
			<p class="mt-1 text-[11px] text-slate-400">{timeline.failureReason ?? timeline.outcome ?? 'No outcome'}</p>
		</li>
	</ol>
	{#if inspecting}
		{@const e = inspecting.event}
		{@const detail = inspecting.detail}
		<div id="timeline-event" class="border-t border-line-faint px-5 py-4 text-[13px]">
			<div class="flex items-start justify-between gap-4">
				<h4 class="font-semibold">
					{describeEvent(e, timeline.httpMethod, timeline.path).title}
					<span class="ml-2 font-mono text-[12px] font-normal text-slate-400">{e.requestMethod} {e.requestPath}</span>
				</h4>
				<button type="button" onclick={() => (inspected = null)} class="text-[12px] text-slate-400 hover:text-slate-200">Close</button>
			</div>
			{#if inspecting.error}
				<p class="mt-3 text-rose-300">{inspecting.error}</p>
			{:else if !detail || !evidence}
				<p class="mt-3 text-slate-500">Loading the request's evidence…</p>
			{:else}
				{@const facts = [
					['Started', clock(e.startedAt)],
					['Finished', detail.completedAt ? clock(detail.completedAt) : PLACEHOLDER],
					['Duration', e.durationMs != null ? `${e.durationMs} ms` : PLACEHOLDER],
					['Target answered', e.upstreamStatusCode ?? PLACEHOLDER],
					...(e.clientStatusCode != null && e.clientStatusCode !== e.upstreamStatusCode ? [['Runner saw', e.clientStatusCode]] : []),
					['Bytes sent', detail.requestBytes ?? PLACEHOLDER],
					['Bytes received', detail.responseBytes ?? PLACEHOLDER],
					...evidence.details
				]}
				<dl class="mt-3 grid grid-cols-2 gap-x-6 gap-y-2 text-[12px] sm:grid-cols-4">
					{#each facts as [label, value] (label)}
						<div><dt class="text-slate-500">{label}</dt><dd class="mt-0.5 text-slate-200">{value}</dd></div>
					{/each}
				</dl>
				{#if evidence.dependencyCalls}
					<h5 class="mt-4 text-[12px] font-semibold text-slate-300">Calls to the dependency: {evidence.dependencyCalls.total}</h5>
					{#if evidence.dependencyCalls.calls.length}
						<ul class="mt-1 space-y-0.5 font-mono text-[11px] text-slate-400">
							{#each evidence.dependencyCalls.calls as call, i (i)}
								<li>+{call.atMs} ms · {call.method} {call.path}{call.injected ? ' · fault applied' : ''}</li>
							{/each}
						</ul>
					{/if}
				{/if}
				{@render answer("Target's response", evidence.headers, evidence.body, detail.responseBytes)}
				{#if evidence.clientBody != null || evidence.clientHeaders.length}
					{@render answer('What the runner saw instead (fault injected)', evidence.clientHeaders, evidence.clientBody, null)}
				{/if}
			{/if}
		</div>
	{/if}
{:else}
	<p class="px-5 py-8 text-center text-xs text-slate-500">No requests were recorded for this scenario.</p>
{/if}
