import assert from 'node:assert/strict';
import { test } from 'node:test';

import { beatPaths, beats, responseTrace, scoreLine } from './pulse.ts';

test('the score line handles no score, one score and equal scores', () => {
  assert.deepEqual(scoreLine([], 390, 136), { points: [], path: '', length: 0, step: 0 });
  const one = scoreLine([70], 390, 136);
  assert.deepEqual(one.points, [{ x: 330, y: 68 }]);
  assert.equal(one.path, 'M0 68 L330 68');
  assert.equal(one.length, 330);
  assert.deepEqual(scoreLine([50, 50], 390, 136).points.map((point) => point.y), [68, 68]);
});

test('the score line keeps the order, stays inside the drawing and puts higher scores higher', () => {
  const { points } = scoreLine([48, 100, 0], 320, 136);
  assert.deepEqual(points.map((point) => point.x), [24, 142, 260]);
  assert.ok(points[1].y < points[0].y && points[0].y < points[2].y);
  assert.ok(points.every((point) => point.y >= 0 && point.y <= 136));
});

const scenario = (result: string, endpoint = 'GET /a') => ({ result, endpoint });

test('there is one beat per scenario in run order, and a dot for everything that was not judged', () => {
  const { beats: list, label } = beats(['Passed', 'Failed', 'Inconclusive', 'Skipped', 'Running', 'Degraded'].map((result) => scenario(result)), 390);
  assert.deepEqual(list, ['pass', 'fail', 'dot', 'dot', 'dot', 'degraded']);
  assert.equal(label, '6 scenarios in run order: 1 failed, 1 degraded, 1 passed, 3 not judged');
});

test('beats narrower than 8 px become one per endpoint with its worst result', () => {
  const many = Array.from({ length: 60 }, (_, index) => scenario(index === 7 ? 'Failed' : index % 2 ? 'Passed' : 'Inconclusive', index < 20 ? 'GET /a' : 'GET /b'));
  const { beats: list, label } = beats(many, 390);
  assert.deepEqual(list, ['fail', 'pass']);
  assert.equal(label, 'Worst result of each of 2 endpoints: 1 failed, 1 passed');
  assert.equal(beats(many.slice(0, 48), 390).beats.length, 48);
  assert.deepEqual(beats([], 390).beats, []);
});

test('beat paths have one move per beat', () => {
  const paths = beatPaths(['fail', 'pass', 'fail', 'dot'], 390, 66);
  assert.deepEqual([paths.fail, paths.degraded, paths.pass, paths.dot].map((path) => path.split('M').length - 1), [2, 0, 1, 1]);
});

test('the response trace marks the fault phase and copes with requests without a time', () => {
  const event = (attemptNo: number, durationMs: number | null, phase: 'baseline' | 'fault' | 'recovery') => ({ attemptNo, durationMs, phase });
  const trace = responseTrace([event(1, 31, 'baseline'), event(2, 46, 'fault'), event(3, null, 'recovery')], 390, 130);
  assert.deepEqual(trace.bands, [{ x: 130, width: 130 }]);
  assert.equal(trace.label, 'Response time of 3 requests: 31 and 46 ms. The fault phase is attempt 2.');
  assert.equal(trace.fault.split('M').length - 1, 1);
  assert.ok(!/NaN|Infinity/.test(trace.line));
  assert.equal(responseTrace([event(1, null, 'baseline')], 390, 130).label, 'Response time of 1 request: no times recorded.');
});
