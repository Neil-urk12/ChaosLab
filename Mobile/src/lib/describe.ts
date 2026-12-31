import type { CategoryScore, FeedRow, ProjectDetail, RunDetail, RunFinding, TestRunRow } from '@web/api';
import { findingCategory, scoringCategoryLabels } from '@web/findings';
import { PLACEHOLDER, dateTime, duration, relative, score, scoreLabel } from '@web/format';
import { feedResult, statusStyles } from '@web/runs';
import { faultLabels } from '@web/scenarios';

import type { Tone } from '@/constants/theme';

import { lowerFirst, midSentence, plural } from './results';
import type { Area } from './verdict';

// Same bands as scoreLabel, on the rounded score that score() shows.
export const scoreTone = (value: number | null | undefined): Tone =>
  value == null ? 'none' : ({ Good: 'good', Fair: 'warn', Poor: 'bad' } as const)[scoreLabel(value)];

// A finding's outcome or a scenario's result.
export const resultTone = (result: string): Tone =>
  result === 'Passed' ? 'good' : result === 'Degraded' ? 'warn' : result === 'Failed' ? 'bad' : 'none';

export const endpointOf = (row: { httpMethod: string; path: string }) => `${row.httpMethod} ${row.path}`;

// The stored category scores under the labels of the web app; a name it does not know shows as it is.
export const areasOf = (breakdown: CategoryScore[] | null | undefined): Area[] =>
  (breakdown ?? []).map((row) => ({ label: scoringCategoryLabels[row.category] ?? row.category, score: row.score }));

// The API's lastRunAt is the time of the latest scored run, not of the latest run.
export const lastScored = (at: string | null) => (at ? `Last scored ${midSentence(relative(at))}` : 'No scored run yet');

// "Good. Last scored today, 09:42"
export const scoreText = (project: { latestScore: number | null; lastRunAt: string | null }) =>
  [project.latestScore != null && scoreLabel(project.latestScore), lastScored(project.lastRunAt)].filter(Boolean).join('. ');

// "Fair, 27/27 scenarios, 4 failed"; a run without a score shows its status instead of the score's label.
export const runRowText = (run: TestRunRow) =>
  [
    run.score == null ? statusStyles[run.status][0] : scoreLabel(run.score),
    `${run.completedScenarios}/${run.totalScenarios} scenarios`,
    `${run.failedFindings} failed`,
    run.environmentName,
  ].join(', ');

// "Completed today, 09:42 in 1m 48s", "Running, started 3 min ago"
export const runWhen = (run: RunDetail) => {
  const status = statusStyles[run.status][0];
  const when = midSentence(relative(run.completedAt ?? run.startedAt ?? run.createdAt));
  if (!run.completedAt) return `${status}, ${run.startedAt ? 'started' : 'created'} ${when}`;
  return `${status} ${when}${run.startedAt ? ` in ${duration(run.startedAt, run.completedAt)}` : ''}`;
};

export const runFields = (run: RunDetail): [string, string][] => [
  ['Status', statusStyles[run.status][0]],
  // Shown as the backend stored it, never worked out from the findings.
  ['Evidence coverage', run.evidenceCoverage == null ? PLACEHOLDER : `${score(run.evidenceCoverage)}%`],
  ['Scenarios', `${run.completedScenarios}/${run.totalScenarios}${run.skippedScenarios ? `, ${run.skippedScenarios} skipped` : ''}`],
  ['Environment', run.environmentName],
  ['Started by', run.requestedBy],
  ['Date', dateTime(run.startedAt ?? run.createdAt)],
  ['Duration', duration(run.startedAt, run.completedAt)],
  ['Scoring version', run.scoringVersion],
];

export const environmentText = ({ defaultEnvironment: target }: ProjectDetail) =>
  target ? `${target.name} at ${target.baseUrl}` : 'No environment set up yet';

export const specText = ({ spec, endpointCount, scenarioCount }: ProjectDetail) =>
  spec
    ? `${spec.title ?? 'Untitled'}, OpenAPI ${spec.openApiVersion}. ${plural(endpointCount, 'endpoint')} and ${plural(scenarioCount, 'scenario')}, imported ${dateTime(spec.importedAt)}.`
    : 'No specification imported yet. It is imported in the web app.';

// "Auth expiry scenario, scored under authentication failure handling"
export const findingSource = (finding: RunFinding) => {
  const category = finding.category ? `scored under ${lowerFirst(scoringCategoryLabels[finding.category] ?? finding.category)}` : findingCategory(finding);
  return finding.scenarioType ? `${faultLabels[finding.scenarioType]} scenario${finding.category ? `, ${category}` : ''}` : category;
};

export const scenarioWhen = (scenario: FeedRow) => {
  if (!scenario.startedAt) return 'Not started';
  const took = duration(scenario.startedAt, scenario.completedAt);
  return `Started ${midSentence(relative(scenario.startedAt))}${took === PLACEHOLDER ? '' : `, took ${took}`}`;
};

// Only failing and degraded scenarios have a stored timeline here, and a run's answer holds only its worst ones.
export const noTimelineText = (scenario: FeedRow) =>
  resultTone(feedResult(scenario)) === 'bad' || resultTone(feedResult(scenario)) === 'warn'
    ? "This scenario's request timeline did not come with the run. The web app shows it."
    : 'Request timelines are kept for the failing and degraded scenarios of a run.';

// What the beat drawing needs of a scenario.
export const beatRow = (scenario: FeedRow) => ({ result: feedResult(scenario), endpoint: endpointOf(scenario) });

// The evidence without what the finding's summary or another field already says.
export function evidenceOf(finding: RunFinding) {
  const { detail, expected, observed, facts = [], interpretation, invariantViolated } = finding.evidence ?? {};
  const seen = observed ?? interpretation?.observed;
  return {
    detail: detail !== finding.summary && detail !== seen ? detail : undefined,
    expected,
    observed: seen,
    alsoObserved: interpretation?.observed !== seen ? interpretation?.observed : undefined,
    suggests: interpretation?.suggests,
    notProven: interpretation?.notProven,
    invariantViolated,
    facts,
    empty: !(detail || expected || seen || interpretation?.suggests || interpretation?.notProven || invariantViolated || facts.length),
  };
}
