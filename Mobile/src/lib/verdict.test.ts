import assert from 'node:assert/strict';
import { test } from 'node:test';

import type { FindingOutcome, RunFinding } from '@web/api';

import { countOutcomes } from './results.ts';
import { groupFixes, projectSentence, runSentence, scenarioSentence, splitAreas, strongSentence, subjectCode, unjudgedSentence } from './verdict.ts';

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
  assert.equal(unjudgedSentence(areas(null, null)), 'Timeout handling and retry behavior have no score in this run.');
  assert.equal(unjudgedSentence(areas(null)), 'Timeout handling has no score in this run.');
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
  assert.equal(scenarioSentence('Failed', 'Fail', 'MalformedJson', 'Malformed JSON'), 'Failed during the malformed JSON scenario.');
  assert.equal(scenarioSentence('Degraded', 'Degraded', 'ServerErrorStorm', '5xx storm'), 'Degraded during the 5xx storm scenario.');
  assert.equal(scenarioSentence('Passed', 'Pass', 'SlowDrip', 'Slow drip'), 'Held up during the slow drip scenario.');
  assert.equal(scenarioSentence('NotApplicable', 'N/A', 'EmptyResponse', 'Empty response'), 'Empty response: not applicable.');
  assert.equal(scenarioSentence('Skipped', 'Skipped', 'Latency', 'Latency'), 'Latency: skipped.');
  assert.equal(scenarioSentence('Passed', 'Pass', 'Baseline', 'Baseline'), 'Baseline: pass.');
});

test('the large number is shown only when the finding is about it', () => {
  const code = (summary: string, status = '200', same = true, hasReadBack = false) => subjectCode(summary, { code: status, same }, hasReadBack);
  assert.equal(code('A request without its credential was answered with 200'), '200');
  assert.equal(code('A request with an invalid credential was rejected with 404 rather than 401 or 403', '404'), '404');
  assert.equal(code('A response read a few bytes at a time got 500 in 200 ms', '500'), '500');
  assert.equal(code('The target answered 503 while its dependency was down, with nothing in its place', '503'), '503');
  assert.equal(code('A developer invariant was violated: the status was 500, allowed: 200, 201', '500'), '500');
  // Another number, or the same one as a time, a count, a path or a value.
  assert.equal(code('The target called GET /rates 9 times during one request'), null);
  assert.equal(code('The target called GET /rates/200 3 times, as little as 200 ms apart'), null);
  assert.equal(code('A 200-byte response was delivered in full over 200 ms of slow reading'), null);
  assert.equal(code('A developer invariant was violated: $.total was 200, expected 500'), null);
  assert.equal(code('The target called GET /rates again 40 ms after the 429, before the 5 s Retry-After', '429'), null);
  // The recovery's own status, also when the fault phase had the same one.
  assert.equal(code('The request after the fault got 500 in 12 ms', '401'), null);
  assert.equal(code('The request after the fault got 500 in 12 ms', '500'), null);
  // A broken invariant's status can be the read-back's; other wordings are still about the fault phase.
  assert.equal(code('A developer invariant was violated: the status was 200, allowed: 404'), '200');
  assert.equal(code('A developer invariant was violated: the status was 200, allowed: 404', '200', true, true), null);
  assert.equal(code('A request without its credential was answered with 200', '200', true, true), '200');
  // No single answer.
  assert.equal(code('A request was answered with 200', '200', false), null);
  assert.equal(subjectCode('A request got no valid response', { code: null, same: false }, false), null);
});
