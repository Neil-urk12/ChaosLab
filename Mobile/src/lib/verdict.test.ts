import assert from 'node:assert/strict';
import { test } from 'node:test';

import type { FindingOutcome, RunFinding } from '@web/api';

import { countOutcomes } from './results.ts';
import { groupFixes, projectSentence, runSentence, scenarioSentence, splitAreas, strongSentence, unjudgedSentence } from './verdict.ts';

const counts = (failed: number, degraded: number, passed = 0, inconclusive = 0) => ({ ...countOutcomes([]), Failed: failed, Degraded: degraded, Passed: passed, Inconclusive: inconclusive });

test('the run sentence counts failed and degraded checks, singular and plural', () => {
  assert.equal(runSentence('Completed', counts(4, 2)), '4 checks failed and 2 were degraded.');
  assert.equal(runSentence('Completed', counts(1, 1)), '1 check failed and 1 was degraded.');
  assert.equal(runSentence('Completed', counts(1, 0)), '1 check failed.');
  assert.equal(runSentence('Completed', counts(0, 1)), '1 check was degraded.');
  assert.equal(runSentence('PartiallyCompleted', counts(0, 3)), '3 checks were degraded.');
});

test('the run sentence covers runs without a failure and runs that did not finish', () => {
  assert.equal(runSentence('Completed', counts(0, 0, 5)), 'Nothing failed.');
  assert.equal(runSentence('Completed', counts(0, 0, 0, 5)), 'Nothing could be judged.');
  assert.equal(runSentence('Completed', counts(0, 0)), 'This run produced no findings.');
  assert.equal(runSentence('PartiallyCompleted', counts(0, 0, 2)), 'Nothing failed, but not every scenario ran.');
  assert.equal(runSentence('PartiallyCompleted', counts(0, 0)), 'Not every scenario ran.');
  assert.equal(runSentence('Failed', counts(0, 0)), 'The run stopped on a runner error.');
  assert.equal(runSentence('Cancelled', counts(0, 0, 2)), 'The run was cancelled.');
  assert.equal(runSentence('Queued', counts(0, 0)), 'Waiting to start.');
  assert.equal(runSentence('Running', counts(0, 0, 3)), 'Still running.');
  assert.equal(runSentence('Running', counts(2, 0)), 'Still running. 2 checks failed so far.');
});

const areas = (...scores: (number | null)[]) => scores.map((score, index) => ({ label: ['Timeout handling', 'Retry behavior', 'Idempotency', 'Response validation'][index], score }));

test('the project sentence names the weakest areas', () => {
  assert.equal(projectSentence('Fair', areas(100, 50, 0, 0)), 'Fair. Idempotency and response validation are the weakest areas.');
  assert.equal(projectSentence('Fair', areas(100, 50, 60, null)), 'Fair. Retry behavior is the weakest area.');
  assert.equal(projectSentence('Poor', areas(0, 0, 0, 40)), 'Poor. 3 areas share the lowest score, 0.');
  assert.equal(projectSentence('Good', areas(100, 100)), 'Good. Every judged area scored 100.');
  assert.equal(projectSentence('Good', areas(100, 85)), 'Good. Every judged area scored 80 or more.');
  assert.equal(projectSentence('Good', []), 'Good.');
});

test('areas are split on the shown score, weakest first', () => {
  const { weak, strong, unjudged } = splitAreas(areas(79.6, 79.4, 10, null));
  assert.deepEqual(weak.map((area) => area.label), ['Idempotency', 'Retry behavior']);
  assert.deepEqual(strong.map((area) => area.label), ['Timeout handling']);
  assert.equal(unjudged.length, 1);
  assert.equal(strongSentence(areas(100)), 'Timeout handling scored 100.');
  assert.equal(strongSentence(areas(100, 100)), 'Timeout handling and retry behavior both scored 100.');
  assert.equal(strongSentence(areas(100, 100, 100)), 'Timeout handling, retry behavior and idempotency all scored 100.');
  assert.equal(strongSentence(areas(100, 88)), 'Timeout handling scored 100 and retry behavior scored 88.');
  assert.equal(unjudgedSentence(areas(null, null)), 'Timeout handling and retry behavior could not be scored.');
});

test('findings with the same recommendation on the same endpoint become one fix', () => {
  const finding = (id: string, title: string | null, path = '/quote', outcome: FindingOutcome = 'Failed'): RunFinding => ({
    id, outcome, severity: 'High', pattern: 'Retry', category: 'Retry', httpMethod: 'GET', path, executionId: null, scenarioId: null,
    scenarioType: 'MalformedJson', summary: `summary ${id}`, evidence: {}, recommendation: title ? { title, text: '' } : null,
  });
  const fixes = groupFixes([finding('1', 'Validate'), finding('2', 'Validate'), finding('3', 'Validate', '/orders'), finding('4', null), finding('5', null), finding('6', 'Validate', '/quote', 'Degraded')]);
  assert.deepEqual(fixes.map((fix) => [fix.id, fix.title, fix.count, fix.outcome]), [
    ['1', 'Validate', 3, 'Failed'],
    ['3', 'Validate', 1, 'Failed'],
    ['4', 'summary 4', 1, 'Failed'],
    ['5', 'summary 5', 1, 'Failed'],
  ]);
});

test('the scenario sentence follows the result', () => {
  assert.equal(scenarioSentence('Failed', 'Fail', 'MalformedJson', 'Malformed JSON'), 'Broke on malformed JSON.');
  assert.equal(scenarioSentence('Degraded', 'Degraded', 'ServerErrorStorm', '5xx storm'), 'Degraded on 5xx storm.');
  assert.equal(scenarioSentence('Skipped', 'Skipped', 'Latency', 'Latency'), 'Latency: skipped.');
  assert.equal(scenarioSentence('Passed', 'Pass', 'Baseline', 'Baseline'), 'Baseline: pass.');
});
