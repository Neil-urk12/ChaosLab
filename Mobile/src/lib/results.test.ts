import assert from 'node:assert/strict';
import { test } from 'node:test';

import type { TimelineEvent } from '@web/api';

import { attempts, changeText, countOutcomes, joinWords, midSentence, outcomeText, requestFailed, stages, statusText, targetAnswer, timing } from './results.ts';

const event = (over: Partial<TimelineEvent> = {}): TimelineEvent => ({
  id: 'e', attemptNo: 1, requestMethod: 'GET', requestPath: '/orders', startedAt: '2026-12-31T09:42:00Z', durationMs: 12,
  clientStatusCode: 200, upstreamStatusCode: 200, outcomeType: 'Forwarded', errorType: null, phase: 'baseline', ...over,
});

test('words, dates and score changes read right in a sentence', () => {
  assert.equal(joinWords([]), '');
  assert.equal(joinWords(['a']), 'a');
  assert.equal(joinWords(['a', 'b']), 'a and b');
  assert.equal(joinWords(['a', 'b', 'c']), 'a, b and c');
  assert.equal(midSentence('Today, 09:42'), 'today, 09:42');
  assert.equal(midSentence('Just now'), 'just now');
  assert.equal(midSentence('Dec 28, 2026 · 14:20'), 'Dec 28, 2026 · 14:20');
  assert.equal(changeText(8, 'RUN-004'), 'Up 8 from RUN-004');
  assert.equal(changeText(-3, 'RUN-004'), 'Down 3 from RUN-004');
  assert.equal(changeText(0, 'RUN-004'), 'No change from RUN-004');
  assert.equal(changeText(null, 'RUN-004'), null);
});

test('outcomes are counted, absent ones as zero', () => {
  assert.deepEqual(countOutcomes([{ outcome: 'Failed' }, { outcome: 'Failed' }, { outcome: 'Passed' }]), {
    Failed: 2, Degraded: 0, Passed: 1, Inconclusive: 0, NotApplicable: 0,
  });
});

test('requests are grouped by consecutive phase and keep their order', () => {
  const phases = (['baseline', 'baseline', 'fault', 'readBack', 'fault', null] as const).map((phase) => event({ phase }));
  assert.deepEqual(stages(phases).map((stage) => [stage.phase, stage.events.length]), [['baseline', 2], ['fault', 1], ['readBack', 1], ['fault', 1], [null, 1]]);
  assert.deepEqual(stages([]), []);
});

test("the target's answer is one code only when every request got the same one", () => {
  assert.deepEqual(targetAnswer([event({ durationMs: 31 }), event({ durationMs: 28 })]), { code: '200', same: true, note: '28 to 31 ms' });
  assert.deepEqual(targetAnswer([event(), event({ upstreamStatusCode: 500 })]), { code: '200, 500', same: false, note: '12 ms' });
  assert.deepEqual(targetAnswer([event(), event({ upstreamStatusCode: null })]), { code: '200', same: false, note: '1 of 2 answered' });
  assert.deepEqual(targetAnswer([event({ durationMs: null })]), { code: '200', same: true, note: '1 request' });
});

test('an injected status is never shown as the answer of the target', () => {
  const synthetic = event({ upstreamStatusCode: null, clientStatusCode: 503, outcomeType: 'SyntheticResponse' });
  assert.deepEqual(targetAnswer([synthetic]), { code: null, same: false, note: 'Answered by ChaosLab instead' });
  assert.equal(targetAnswer([event({ upstreamStatusCode: null, outcomeType: 'Dropped' })]).note, 'No answer from the target');
  assert.equal(statusText(synthetic), 'Client saw 503, no status from the target');
  assert.equal(statusText(event({ clientStatusCode: 200, upstreamStatusCode: 500 })), 'Client saw 200, target answered 500');
  assert.equal(statusText(event()), "Client saw 200, the target's own answer");
  assert.equal(statusText(event({ clientStatusCode: null, upstreamStatusCode: null })), 'Client saw no status, no status from the target');
  assert.equal(requestFailed(synthetic), false);
  assert.equal(requestFailed(event({ upstreamStatusCode: 500 })), true);
  assert.equal(requestFailed(event({ upstreamStatusCode: null, outcomeType: 'Timeout' })), true);
  assert.equal(outcomeText(event({ outcomeType: 'ConnectionError', errorType: 'SocketException' })), 'connection error, SocketException');
});

test('attempts and times cover one request or a range', () => {
  assert.equal(attempts([event({ attemptNo: 4 })]), 'attempt 4');
  assert.equal(attempts([event({ attemptNo: 4 }), event({ attemptNo: 6 })]), 'attempts 4 to 6');
  assert.equal(timing([event({ durationMs: null })]), null);
});
