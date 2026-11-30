<script lang="ts">
	import type { Severity } from '$lib/api';
	import RequestTimeline from '$lib/components/RequestTimeline.svelte';
	import { findingCategory, outcomeLabels } from '$lib/findings';
	import { dateTime, duration, PLACEHOLDER } from '$lib/format';
	import { feedResult, feedResultStyles, runLabel } from '$lib/runs';
	import { categories as faultCategories, describeInvariant, describeParameters, faultLabels } from '$lib/scenarios';

	// One scenario of a run, whatever its outcome (FeaturesFlow 2.20).
	let { data } = $props();
	const project = $derived(data.project);
	const scenario = $derived(data.scenario);
	const timeline = $derived(scenario.timeline);
	const findings = $derived(data.findings);
	const run = $derived({ number: scenario.runNumber });
	const runHref = $derived(`/projects/${project.id}/runs/${scenario.runId}`);
	// The execution's own outcome is the one the runner took from its worst finding.
	const result = $derived(feedResult({ status: scenario.status, outcome: timeline.outcome, findings: [] }));

	const severityStyles: Record<Severity, string> = {
		Critical: 'bg-rose-500/15 text-rose-300',
		High: 'bg-amber-500/15 text-amber-300',
		Medium: 'bg-sky-500/15 text-sky-300',
		Low: 'bg-slate-500/15 text-slate-300',
		Info: 'bg-slate-500/15 text-slate-400'
	};
	const methodTone = (method: string) =>
		method === 'GET' ? 'text-sky-400' : method === 'POST' ? 'text-emerald-400' : method === 'DELETE' ? 'text-rose-400' : 'text-amber-400';

	const card = 'rounded-lg border border-line';
	const chip = 'inline-flex items-center gap-1.5 rounded px-2 py-0.5 text-[11px] whitespace-nowrap';
	const eyebrow = 'text-[10px] font-semibold tracking-wider text-slate-500 uppercase';
</script>

<svelte:head><title>{faultLabels[timeline.scenarioType]} · {runLabel(run)} · {project.name} · Chaos Lab</title></svelte:head>

<a href={runHref} class="mt-8 inline-flex items-center gap-2 text-xs text-accent-ink hover:text-accent-ink-strong">
	<span aria-hidden="true">←</span> {runLabel(run)} results
</a>

<div class="mt-4">
	<div class="flex flex-wrap items-center gap-3">
		<h2 class="text-xl font-bold">{faultLabels[timeline.scenarioType]}</h2>
		<span class="{chip} {feedResultStyles[result][1]}"><span class="size-1.5 rounded-full bg-current" aria-hidden="true"></span>{feedResultStyles[result][0]}</span>
	</div>
	<p class="mt-1 flex flex-wrap items-center gap-2 text-xs text-slate-400">
		<span class="font-mono text-[11px] font-semibold {methodTone(timeline.httpMethod)}">{timeline.httpMethod}</span>
		<span class="font-mono text-[13px] text-slate-200">{timeline.path}</span>
		<span>· {faultCategories[timeline.scenarioType]} · {scenario.startedAt ? `${dateTime(scenario.startedAt)} · ${duration(scenario.startedAt, timeline.completedAt)}` : 'Not started'}</span>
	</p>
</div>

<div class="mt-6 grid gap-5 md:grid-cols-3">
	<section class="{card} px-5 py-4" aria-label="Fault">
		<p class={eyebrow}>Fault</p>
		<p class="mt-2 text-[13px] text-slate-200">{describeParameters(timeline.scenarioType, scenario.parameters) || faultLabels[timeline.scenarioType]}</p>
	</section>
	<section class="{card} px-5 py-4" aria-label="Expected">
		<p class={eyebrow}>Expected</p>
		{#if scenario.invariants.length}
			<ul class="mt-2 space-y-1.5 text-[13px]">
				{#each scenario.invariants as invariant, i (i)}
					{@const [title, detail] = describeInvariant(invariant)}
					<li><span class="text-slate-200">{title}</span>{#if detail}<span class="block text-[11px] text-slate-400">{detail}</span>{/if}</li>
				{/each}
			</ul>
		{:else}
			<p class="mt-2 text-[13px] text-slate-400">No invariant set</p>
		{/if}
	</section>
	<section class="{card} px-5 py-4" aria-label="Outcome">
		<p class={eyebrow}>Outcome</p>
		<p class="mt-2 text-[13px] text-slate-200">{timeline.failureReason ?? (timeline.outcome ? outcomeLabels[timeline.outcome] : PLACEHOLDER)}</p>
	</section>
</div>

<section class="{card} mt-5">
	<div class="border-b border-line-faint px-5 py-4">
		<h3 class="font-semibold">Findings</h3>
		<p class="mt-1 text-[11px] text-slate-500">What the evaluator concluded from this scenario's requests.</p>
	</div>
	{#if findings.length}
		<ul class="divide-y divide-line-faint">
			{#each findings as f (f.id)}
				<li class="px-5 py-4">
					<p class="flex flex-wrap items-center gap-2">
						<span class="{chip} {severityStyles[f.severity]}">{f.severity}</span>
						<span class="text-[11px] text-slate-400">{findingCategory(f)} · {outcomeLabels[f.outcome]}</span>
					</p>
					<p class="mt-1 text-[13px] text-slate-200">{f.summary}</p>
					{#if f.evidence.expected || f.evidence.observed}
						<dl class="mt-2 grid gap-x-6 gap-y-1 text-[12px] sm:grid-cols-2">
							{#if f.evidence.expected}<div><dt class="text-slate-500">Expected</dt><dd class="text-slate-300">{f.evidence.expected}</dd></div>{/if}
							{#if f.evidence.observed}<div><dt class="text-slate-500">Observed</dt><dd class="text-slate-300">{f.evidence.observed}</dd></div>{/if}
						</dl>
					{/if}
					{#if f.recommendation}
						<div class="mt-3 rounded-md border border-line bg-panel px-4 py-3 text-[13px]">
							<p class="font-semibold">{f.recommendation.title}</p>
							<p class="mt-1 text-slate-300">{f.recommendation.text}</p>
						</div>
					{/if}
				</li>
			{/each}
		</ul>
	{:else}
		<p class="px-5 py-8 text-center text-xs text-slate-500">No findings for this scenario.</p>
	{/if}
</section>

<section id="timeline" class="{card} mt-5">
	<div class="border-b border-line-faint px-5 py-4">
		<h3 class="font-semibold">Request timeline</h3>
		<p class="mt-1 text-[11px] text-slate-500">Every request this scenario sent, in order. Open one for its stored evidence.</p>
	</div>
	<RequestTimeline projectId={project.id} runId={scenario.runId} {timeline} />
</section>
