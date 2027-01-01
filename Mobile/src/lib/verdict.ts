// The sentences of the Verdict look. Each one says only what its rule checked. No React Native imports, and only types
// from the web app, so it runs under `node --test`; labels are passed in.
import type { FindingOutcome, RunFinding, ScenarioType, TestRunStatus } from '@web/api';

import { aboutRecovery, joinWords, lowerFirst, plural, type targetAnswer } from './results.ts';

type Counts = Record<FindingOutcome, number>;
export type Area = { label: string; score: number | null };

const upperFirst = (text: string) => text.charAt(0).toUpperCase() + text.slice(1);

// "4 checks failed and 2 were degraded"; null when neither happened.
function troubles({ Failed: failed, Degraded: degraded }: Counts) {
  const were = degraded === 1 ? 'was' : 'were';
  if (failed && degraded) return `${plural(failed, 'check')} failed and ${degraded} ${were} degraded`;
  if (failed) return `${plural(failed, 'check')} failed`;
  return degraded ? `${plural(degraded, 'check')} ${were} degraded` : null;
}

export function runSentence(status: TestRunStatus, counts: Counts) {
  const trouble = troubles(counts);
  if (status === 'Queued') return 'Waiting to start.';
  if (status === 'Running') return trouble ? `Still running. ${trouble} so far.` : 'Still running.';
  if (trouble) return `${trouble}.`;
  if (status === 'Failed') return 'The run stopped on a runner error.';
  if (status === 'Cancelled') return 'The run was cancelled.';
  if (status === 'PartiallyCompleted') return counts.Passed ? 'Nothing failed, but not every scenario ran.' : 'Not every scenario ran.';
  if (counts.Passed) return 'Nothing failed.';
  return counts.Inconclusive || counts.NotApplicable ? 'Nothing could be judged.' : 'This run produced no findings.';
}

// Judged on the rounded score, the one that is shown.
const shown = (area: Area) => (area.score == null ? null : Math.round(area.score));

export function splitAreas(areas: Area[]) {
  const judged = areas.filter((area) => area.score != null);
  return {
    weak: judged.filter((area) => shown(area)! < 80).sort((a, b) => a.score! - b.score!),
    strong: judged.filter((area) => shown(area)! >= 80),
    unjudged: areas.filter((area) => area.score == null),
  };
}

// The score's label, then the weakest areas; above two that tie, only how many.
export function projectSentence(label: string, areas: Area[]) {
  const { weak, strong } = splitAreas(areas);
  if (!weak.length) {
    if (!strong.length) return `${label}.`;
    return `${label}. ${strong.every((area) => shown(area) === 100) ? 'Every judged area scored 100.' : 'Every judged area scored 80 or more.'}`;
  }
  const lowest = shown(weak[0]);
  const names = weak.filter((area) => shown(area) === lowest).map((area) => lowerFirst(area.label));
  if (names.length > 2) return `${label}. ${names.length} areas share the lowest score, ${lowest}.`;
  return `${label}. ${upperFirst(joinWords(names))} ${names.length === 1 ? 'is the weakest area' : 'are the weakest areas'}.`;
}

// "Timeout handling and idempotency both scored 100.", or each area with its score.
export function strongSentence(strong: Area[]) {
  const names = strong.map((area, index) => (index ? lowerFirst(area.label) : area.label));
  if (strong.every((area) => shown(area) === 100)) return `${joinWords(names)} ${['', '', 'both '][strong.length] ?? 'all '}scored 100.`;
  return `${joinWords(names.map((name, index) => `${name} scored ${shown(strong[index])}`))}.`;
}

export const unjudgedSentence = (areas: Area[]) =>
  `${joinWords(areas.map((area, index) => (index ? lowerFirst(area.label) : area.label)))} ${areas.length === 1 ? 'has' : 'have'} no score in this run.`;

// Findings that need the same change on the same endpoint, in the order given: worst first, so a group takes its
// outcome and severity from its first finding. One without a recommendation stands alone under its own summary.
export function groupFixes(findings: Pick<RunFinding, 'id' | 'outcome' | 'severity' | 'httpMethod' | 'path' | 'summary' | 'recommendation'>[]) {
  const groups = new Map<string, { id: string; title: string; endpoint: string; count: number; outcome: FindingOutcome; severity: string }>();
  for (const { id, outcome, severity, httpMethod, path, summary, recommendation } of findings) {
    const endpoint = `${httpMethod} ${path}`;
    const key = recommendation ? `${recommendation.title}|${endpoint}` : id;
    const group = groups.get(key);
    if (group) group.count++;
    else groups.set(key, { id, title: recommendation?.title ?? summary, endpoint, count: 1, outcome, severity });
  }
  return [...groups.values()];
}

// The fault phase's status as the large number of a finding, or null when the finding is about something else. One number
// speaks for the phase only when all its answers were the same, and the summary has to give it as an answer: a number in
// a time, a size, a count, or a path is not one, and a summary about the recovery names the recovery's status.
// "The status was" is a broken invariant's wording, which can be about a read-back request when the scenario sent one.
export function subjectCode(summary: string, { code, same }: Pick<ReturnType<typeof targetAnswer>, 'code' | 'same'>, hasReadBack: boolean) {
  if (!code || !same || aboutRecovery(summary) || (hasReadBack && summary.includes('the status was'))) return null;
  return new RegExp(`\\b(answered|answered with|rejected with|got|the status was) ${code}\\b(?! ms)`).test(summary) ? code : null;
}

const scenarioWords: Record<string, string> = { Failed: 'Failed', Degraded: 'Degraded', Passed: 'Held up' };

// "Failed during the malformed JSON scenario.", which does not say that the fault was the cause. One that was not judged,
// or applies no fault, shows its result's label: "Baseline: pass."
export const scenarioSentence = (result: string, resultLabel: string, type: ScenarioType, fault: string) =>
  scenarioWords[result] && type !== 'Baseline' ? `${scenarioWords[result]} during the ${lowerFirst(fault)} scenario.` : `${fault}: ${result === 'NotApplicable' ? 'not applicable' : lowerFirst(resultLabel)}.`;
