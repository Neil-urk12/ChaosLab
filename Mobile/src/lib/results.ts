// Wording and grouping of run results that both looks use. No React Native imports, and only types from the web app,
// so it runs under `node --test`; labels are passed in.
import type { FindingOutcome, RunFinding, TimelineEvent } from '@web/api';

export const OUTCOMES: FindingOutcome[] = ['Failed', 'Degraded', 'Inconclusive', 'Passed', 'NotApplicable'];

// Sorts by worst outcome, then by the order of `severities`, highest first.
export const worstFirst = (severities: string[]) => (a: Pick<RunFinding, 'outcome' | 'severity'>, b: Pick<RunFinding, 'outcome' | 'severity'>) =>
  OUTCOMES.indexOf(a.outcome) - OUTCOMES.indexOf(b.outcome) || severities.indexOf(a.severity) - severities.indexOf(b.severity);

// The load of a screen that shows one row of the run: without that row, an error takes the place of its content.
export const orMissing = <L extends { loading: boolean; error: string | null }>(load: L, row: unknown, message: string): L =>
  row || load.loading ? load : { ...load, loading: true, error: load.error ?? message };

export const plural = (count: number, one: string, many = `${one}s`) => `${count} ${count === 1 ? one : many}`;

// "a", "a and b", "a, b and c".
export const joinWords = (words: string[]) => (words.length < 2 ? words.join('') : `${words.slice(0, -1).join(', ')} and ${words.at(-1)}`);

export const lowerFirst = (text: string) => text.charAt(0).toLowerCase() + text.slice(1);

// relative() inside a sentence: "Today, 09:42" loses its capital, "Dec 28, 2026" keeps it.
export const midSentence = (when: string) => (/^(Today|Yesterday|Just)\b/.test(when) ? lowerFirst(when) : when);

// "Up 8 from RUN-004"; null when one of the scores is missing.
export const changeText = (change: number | null, from: string) =>
  change == null ? null : change === 0 ? `No change from ${from}` : `${change > 0 ? 'Up' : 'Down'} ${Math.abs(change)} from ${from}`;

export const countOutcomes = (findings: { outcome: FindingOutcome }[]) => {
  const counts: Record<FindingOutcome, number> = { Failed: 0, Degraded: 0, Passed: 0, Inconclusive: 0, NotApplicable: 0 };
  for (const finding of findings) counts[finding.outcome]++;
  return counts;
};

// Consecutive requests of the same phase, in the order they were sent.
export function stages<E extends Pick<TimelineEvent, 'phase'>>(events: E[]) {
  const groups: { phase: E['phase']; events: E[] }[] = [];
  for (const event of events) {
    const last = groups.at(-1);
    if (last && last.phase === event.phase) last.events.push(event);
    else groups.push({ phase: event.phase, events: [event] });
  }
  return groups;
}

type Answer = Pick<TimelineEvent, 'upstreamStatusCode' | 'durationMs' | 'outcomeType'>;

// "12 ms", "28 to 31 ms"; null when no request has a stored time.
export function timing(events: Pick<TimelineEvent, 'durationMs'>[]) {
  const times = events.flatMap((event) => event.durationMs ?? []);
  if (!times.length) return null;
  const [low, high] = [Math.min(...times), Math.max(...times)];
  return low === high ? `${low} ms` : `${low} to ${high} ms`;
}

// What the target itself answered to these requests. `code` is null when it sent no status, and `same` is false when
// its answers differed or some are missing, so that one number would not speak for all of them.
export function targetAnswer(events: Answer[]): { code: string | null; same: boolean; note: string } {
  const answered = events.filter((event) => event.upstreamStatusCode != null);
  if (!answered.length) {
    const all = (outcome: Answer['outcomeType']) => events.every((event) => event.outcomeType === outcome);
    return { code: null, same: false, note: all('SyntheticResponse') ? 'Answered by ChaosLab instead' : all('Dropped') ? 'ChaosLab closed the connection' : 'No answer from the target' };
  }
  const codes = [...new Set(answered.map((event) => String(event.upstreamStatusCode)))];
  const same = codes.length === 1 && answered.length === events.length;
  const missing = answered.length < events.length ? `${answered.length} of ${events.length} answered` : null;
  return { code: codes.join(', '), same, note: missing ?? timing(events) ?? plural(events.length, 'request') };
}

// "attempt 4", "attempts 4 to 6".
export function attempts(events: Pick<TimelineEvent, 'attemptNo'>[]) {
  const numbers = events.map((event) => event.attemptNo);
  const [low, high] = [Math.min(...numbers), Math.max(...numbers)];
  return low === high ? `attempt ${low}` : `attempts ${low} to ${high}`;
}

// The client and the target can see different statuses while a fault is applied, so both are named. A modified response
// can keep the status: ChaosLab then replaced the body or only slowed its delivery.
export function statusText(event: Pick<TimelineEvent, 'clientStatusCode' | 'upstreamStatusCode' | 'outcomeType'>) {
  const { clientStatusCode: client, upstreamStatusCode: target } = event;
  if (client != null && client === target) return `Client saw ${client}, the target's own ${event.outcomeType === 'ModifiedResponse' ? 'status with the fault applied' : 'answer'}`;
  return `Client saw ${client ?? 'no status'}, ${target == null ? 'no status from the target' : `target answered ${target}`}`;
}

// "SyntheticResponse" and its error, as "synthetic response, SocketException".
export const outcomeText = (event: Pick<TimelineEvent, 'outcomeType' | 'errorType'>) =>
  [event.outcomeType.replace(/([a-z])([A-Z])/g, '$1 $2').toLowerCase(), event.errorType].filter(Boolean).join(', ');

// An injected status is ChaosLab's doing; only the target's own answer, or none at all, counts as a failed request.
export const requestFailed = (event: Pick<TimelineEvent, 'outcomeType' | 'upstreamStatusCode'>) =>
  ['Dropped', 'Timeout', 'ConnectionError'].includes(event.outcomeType) ||
  (event.upstreamStatusCode ?? (event.outcomeType === 'SyntheticResponse' ? 0 : 500)) >= 500;

// The evaluator's usual wordings for a finding about the recovery: it starts with the request after the fault, names the
// attempt that failed, or says that a circuit breaker stayed open. Other wordings about a recovery are not recognized.
export const aboutRecovery = (summary: string, events: Pick<TimelineEvent, 'phase' | 'attemptNo'>[] = []) =>
  summary.startsWith('The request after') ||
  summary.includes('still not answering normally') ||
  events.some((event) => event.phase === 'recovery' && summary.includes(`attempt ${event.attemptNo} got`));

// A broken invariant's wording does not say which request broke it: with a read-back in the scenario, it can be that one.
export const maybeAboutReadBack = (summary: string, events: Pick<TimelineEvent, 'phase'>[]) =>
  summary.startsWith('A developer invariant was violated') && events.some((event) => event.phase === 'readBack');

type Judged = Pick<TimelineEvent, 'outcomeType' | 'upstreamStatusCode' | 'errorType'>;

// The evaluator judges the last request after the fault: earlier ones can meet a circuit breaker that is still open. A
// target that rejects it has not recovered, unless no baseline request shows that it accepts the request at all; an
// answer that was cut short is neither good nor bad. After a baseline request that did not succeed, nothing can be judged.
export function recoveryTone(events: Judged[], baseline: Judged[]) {
  const last = events.at(-1);
  if (!last || baseline.some((event) => (event.upstreamStatusCode ?? 500) >= 400 || event.errorType)) return 'dim';
  if (requestFailed(last)) return 'bad';
  if ((last.upstreamStatusCode ?? 0) >= 400) return baseline.length ? 'bad' : 'dim';
  return last.upstreamStatusCode != null && !last.errorType ? 'good' : 'dim';
}
