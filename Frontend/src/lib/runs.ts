import type { FeedRow, ProjectRole, RunFinding, RunHistoryRow, Scenario, TestRunStatus, TimelineEvent } from './api';
import { isStateChanging } from './scenarios';

// Date range used when the URL names none.
export const DEFAULT_DAYS = '30';

export const DAY_RANGES = [
	['7', 'Last 7 days'],
	['30', 'Last 30 days'],
	['90', 'Last 90 days'],
	['all', 'All time']
] as const;

// A days value outside the menu would filter while the menu showed nothing, so it falls back to the default.
export const dayRange = (raw: string | null): string => (DAY_RANGES.some(([value]) => value === raw) ? raw! : DEFAULT_DAYS);

// Page numbers for the pager: first, last and current ±2; null marks a gap. Keeps the pager narrow however many pages there are.
export function pageWindow(current: number, count: number): (number | null)[] {
	const items: (number | null)[] = [];
	for (let n = 1; n <= count; n++) {
		if (n === 1 || n === count || Math.abs(n - current) <= 2) items.push(n);
		else if (items.at(-1) !== null) items.push(null);
	}
	return items;
}

// Run links forward only a GUID: the API answers anything else with 400, which would show a run that exists as not found.
export const isGuid = (value: string | null) => /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i.test(value ?? '');

export const runLabel = (run: Pick<RunHistoryRow, 'number'>) => `RUN-${String(run.number).padStart(3, '0')}`;

// Two runs compare meaningfully only on the same environment and scoring version, once both have finished:
// an unfinished run's checks would show as not run, and the compare page does not refresh.
export function compareProblem(runs: Pick<RunHistoryRow, 'environmentName' | 'scoringVersion' | 'status'>[]) {
	if (runs.length !== 2) return 'Select exactly two runs to compare';
	const [a, b] = runs;
	if ([a, b].some((run) => run.status === 'Queued' || run.status === 'Running')) return 'A selected run has not finished';
	if (a.environmentName !== b.environmentName) return 'Runs use different environments';
	if (a.scoringVersion !== b.scoringVersion) return 'Runs use different scoring versions';
	return null;
}

// [label, chip classes] per run status.
export const statusStyles: Record<TestRunStatus, [string, string]> = {
	Queued: ['Queued', 'bg-sky-500/10 text-sky-300'],
	Running: ['Running', 'bg-accent-tint text-accent-ink'],
	Completed: ['Completed', 'bg-emerald-500/10 text-emerald-300'],
	PartiallyCompleted: ['Partially completed', 'bg-amber-500/10 text-amber-300'],
	Cancelled: ['Cancelled', 'bg-slate-500/10 text-slate-400'],
	// A failed run is a runner problem; target failures are findings, not run status.
	Failed: ['Failed · runner error', 'bg-rose-500/10 text-rose-300']
};

export type FeedResult = 'Running' | 'Passed' | 'Degraded' | 'Failed' | 'Inconclusive' | 'NotApplicable' | 'Evaluating' | 'RunnerError' | 'Skipped';

// A row's result in the live feed: the worst finding once evaluated, else the execution's own outcome.
// Runner errors and skips are ChaosLab's problems, never the target's.
export function feedResult(row: Pick<FeedRow, 'status' | 'outcome' | 'findings'>): FeedResult {
	if (row.status === 'Running' || row.status === 'Queued') return 'Running';
	if (row.status === 'Skipped') return 'Skipped';
	if (row.status === 'Failed') return 'RunnerError';
	return row.findings[0]?.outcome ?? row.outcome ?? 'Evaluating';
}

// [label, chip classes] per feed result.
export const feedResultStyles: Record<FeedResult, [string, string]> = {
	Running: ['Running', 'bg-accent-tint text-accent-ink'],
	Passed: ['Pass', 'bg-emerald-500/10 text-emerald-300'],
	Degraded: ['Degraded', 'bg-amber-500/10 text-amber-300'],
	Failed: ['Fail', 'bg-rose-500/10 text-rose-300'],
	Inconclusive: ['Inconclusive', 'bg-slate-500/10 text-slate-300'],
	NotApplicable: ['N/A', 'bg-slate-500/10 text-slate-400'],
	Evaluating: ['Evaluating', 'bg-slate-500/10 text-slate-400'],
	RunnerError: ['Runner error', 'bg-slate-500/10 text-slate-300'],
	Skipped: ['Skipped', 'bg-slate-500/10 text-slate-400']
};

// Linear estimate from the pace so far; null until one scenario has finished.
export function remainingMs(elapsedMs: number, done: number, total: number): number | null {
	if (done <= 0 || elapsedMs <= 0) return null;
	return Math.max(0, Math.round((elapsedMs / done) * (total - done)));
}

// "3m 05s", "42s".
export function clockDuration(ms: number) {
	const seconds = Math.max(0, Math.round(ms / 1000));
	const minutes = Math.floor(seconds / 60);
	return minutes ? `${minutes}m ${String(seconds % 60).padStart(2, '0')}s` : `${seconds}s`;
}

// Mirrors CreateRun on the backend: these scenarios can create records, so a run that includes them needs confirmation.
export const needsConfirmation = (s: Pick<Scenario, 'httpMethod' | 'type'>) => isStateChanging(s.httpMethod) || s.type === 'DuplicateRequest';

// Per-endpoint counts of the scenarios that need confirmation, in the order given.
export function confirmationRows(scenarios: Pick<Scenario, 'endpointId' | 'httpMethod' | 'path' | 'type'>[]) {
	const rows = new Map<string, { httpMethod: string; path: string; count: number; duplicates: number }>();
	for (const s of scenarios.filter(needsConfirmation)) {
		const row = rows.get(s.endpointId) ?? { httpMethod: s.httpMethod, path: s.path, count: 0, duplicates: 0 };
		row.count++;
		if (s.type === 'DuplicateRequest') row.duplicates++;
		rows.set(s.endpointId, row);
	}
	return [...rows.values()];
}

// Catalog scenarios behind a run's failed or degraded findings, once each: what "Rerun failed" selects.
export const rerunScenarioIds = (findings: Pick<RunFinding, 'outcome' | 'scenarioId'>[]) => [
	...new Set(findings.filter((f) => (f.outcome === 'Failed' || f.outcome === 'Degraded') && f.scenarioId).map((f) => f.scenarioId!))
];

// Owners and editors can start and cancel runs; viewers and non-members can't. The backend answers 403 regardless.
export function canStartRuns(project: { members: { userId: string; role: ProjectRole }[] }, me: { id: string }) {
	const role = project.members.find((m) => m.userId === me.id)?.role;
	return role === 'Owner' || role === 'Editor';
}

// Labels of the scenario's own keys in a request's stored evidence (RunExecutor); an unknown key shows as it is.
const evidenceLabels: Record<string, string> = {
	runnerAttempt: 'Runner try',
	delayMs: 'Delay (ms)',
	mode: 'Mode',
	copy: 'Copy',
	key: 'Idempotency key',
	credential: 'Credential',
	sent: 'Credential sent',
	dependency: 'Dependency',
	invariant: 'Invariant',
	resetFailed: 'Reset before this request'
};
const shownApart = new Set(['phase', 'headers', 'body', 'clientHeaders', 'clientBody', 'dependencyCalls']);

type DependencyCall = { atMs: number; method: string; path: string; injected: boolean };

// Splits one request's stored evidence (ObservationDetail.metadata) into the target's answer, what a fault made the
// runner see instead, the calls the target made to its dependency, and the scenario's other details.
export function observationEvidence(metadata: Record<string, unknown>) {
	const entries = (value: unknown) => Object.entries((value ?? {}) as Record<string, string>);
	const calls = metadata.dependencyCalls as { total: number; calls: DependencyCall[] } | undefined;
	return {
		headers: entries(metadata.headers),
		body: typeof metadata.body === 'string' ? metadata.body : null,
		clientHeaders: entries(metadata.clientHeaders),
		clientBody: typeof metadata.clientBody === 'string' ? metadata.clientBody : null,
		dependencyCalls: calls ?? null,
		details: Object.entries(metadata)
			.filter(([key, value]) => !shownApart.has(key) && value != null)
			// The stored invariant is the scenario's 0-based index; people count from 1.
			.map(([key, value]) => [evidenceLabels[key] ?? key, key === 'invariant' ? `#${Number(value) + 1}` : String(value)] as const)
	};
}

// Where a timeline request sits in the experiment. The first fault-phase request starts the phase, whether or not
// its own answer was faulted (a storm below probability 1 lets some through).
// Same words as the PDF report (Backend/Features/Reports/ReportDocument.cs PhaseLabel).
export function phaseLabel(events: Pick<TimelineEvent, 'phase'>[], index: number): string | null {
	switch (events[index].phase) {
		case 'baseline':
			return 'Baseline';
		case 'fault':
			return events.findIndex((e) => e.phase === 'fault') === index ? 'Fault phase starts' : 'During fault';
		case 'recovery':
			return 'Recovery';
		default:
			return null;
	}
}

// Time of day to the millisecond, for timeline requests.
export const preciseClock = (iso: string) =>
	new Date(iso).toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit', second: '2-digit', fractionalSecondDigits: 3, hour12: false });

// Dot tone and caption of one observed request of a scenario on `method` `path`.
export function describeEvent(e: TimelineEvent, method: string, path: string) {
	const status = e.clientStatusCode ?? e.upstreamStatusCode;
	const injected = e.outcomeType === 'SyntheticResponse' || e.outcomeType === 'ModifiedResponse';
	// An injected 503 is ChaosLab's doing; only the target's own answer counts as its failure.
	const failed =
		['Dropped', 'Timeout', 'ConnectionError', 'ProxyError'].includes(e.outcomeType) ||
		((injected ? e.upstreamStatusCode : status) ?? 0) >= 500;
	const readBack = e.requestMethod !== method || e.requestPath !== path;
	return {
		tone: failed ? 'bg-rose-400' : injected || (status ?? 0) >= 400 ? 'bg-amber-400' : 'bg-emerald-400',
		title: readBack ? 'Read-back' : `Attempt ${e.attemptNo}`,
		detail: [
			readBack ? `${e.requestMethod} ${e.requestPath}` : null,
			status ?? e.outcomeType.replace(/([a-z])([A-Z])/g, '$1 $2').toLowerCase(),
			!injected
				? null
				: e.upstreamStatusCode != null && e.upstreamStatusCode !== status
					? `fault injected, target answered ${e.upstreamStatusCode}`
					: 'fault injected',
			e.durationMs != null ? `${e.durationMs} ms` : null,
			e.errorType
		]
			.filter((part) => part != null)
			.join(' · ')
	};
}
