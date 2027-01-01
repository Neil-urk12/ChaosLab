// Geometry of the Pulse drawings. No React Native imports, so it runs under `node --test`.
import type { TimelineEvent } from '@web/api';

import { attempts, joinWords, plural } from './results.ts';

const round = (value: number) => Math.round(value * 10) / 10;

// The score line, oldest first: it enters from the left edge and stops short of the right one. Scaled to the data
// range, so small changes stay visible.
export function scoreLine(scores: number[], width: number, height: number) {
  if (!scores.length) return { points: [], path: '', length: 0, step: 0 };
  const [low, high] = [Math.min(...scores) - 12, Math.max(...scores) + 12];
  const [left, right] = [24, 60];
  const step = scores.length > 1 ? (width - left - right) / (scores.length - 1) : 0;
  const points = scores.map((value, index) => ({
    // A single score sits at the end of a flat line.
    x: round(scores.length > 1 ? left + index * step : width - right),
    y: round(height - 20 - ((value - low) / (high - low)) * (height - 40)),
  }));
  let length = points[0].x;
  for (let i = 1; i < points.length; i++) length += Math.hypot(points[i].x - points[i - 1].x, points[i].y - points[i - 1].y);
  return { points, path: `M0 ${points[0].y} L${points.map((point) => `${point.x} ${point.y}`).join(' L')}`, length: Math.ceil(length), step };
}

export type Beat = 'fail' | 'degraded' | 'pass' | 'dot';

const WORST: Beat[] = ['fail', 'degraded', 'pass', 'dot'];
const beatOf = (result: string): Beat => (result === 'Failed' ? 'fail' : result === 'Degraded' ? 'degraded' : result === 'Passed' ? 'pass' : 'dot');

// One beat per scenario in run order. When they would be narrower than 8 px, one per endpoint with its worst result.
export function beats(scenarios: { result: string; endpoint: string }[], width: number) {
  const all = scenarios.map((scenario) => beatOf(scenario.result));
  const perEndpoint = all.length > 0 && width / all.length < 8;
  const worst = new Map<string, Beat>();
  scenarios.forEach(({ endpoint }, index) => {
    const seen = worst.get(endpoint);
    if (!seen || WORST.indexOf(all[index]) < WORST.indexOf(seen)) worst.set(endpoint, all[index]);
  });
  const shown = perEndpoint ? [...worst.values()] : all;
  const count = (beat: Beat) => shown.filter((other) => other === beat).length;
  const words = ([['fail', 'failed'], ['degraded', 'degraded'], ['pass', 'passed'], ['dot', 'not judged']] as const)
    .filter(([beat]) => count(beat))
    .map(([beat, word]) => `${count(beat)} ${word}`);
  const what = perEndpoint ? `Worst result of each of ${plural(shown.length, 'endpoint')}` : `${plural(shown.length, 'scenario')} in run order`;
  return { beats: shown, label: `${what}: ${words.join(', ')}` };
}

// x and y steps of each beat's strokes, and its width.
const SHAPES: Record<Exclude<Beat, 'dot'>, { width: number; strokes: [number, number][] }> = {
  fail: { width: 14, strokes: [[4, -58], [6, 94], [4, -36]] },
  degraded: { width: 12, strokes: [[4, -30], [5, 44], [3, -14]] },
  pass: { width: 10, strokes: [[3, -9], [4, 16], [3, -7]] },
};

// One path per kind of beat, along a line at `middle`. A dot is a zero-length stroke with a round cap.
export function beatPaths(list: Beat[], width: number, middle: number) {
  const paths: Record<Beat, string> = { fail: '', degraded: '', pass: '', dot: '' };
  const step = width / (list.length || 1);
  const scale = Math.min(1, step / 14.4);
  list.forEach((beat, index) => {
    if (beat === 'dot') {
      paths.dot += `M${round((index + 0.5) * step)} ${middle}h0.01`;
      return;
    }
    const { width: wide, strokes } = SHAPES[beat];
    paths[beat] += `M${round(index * step + (step - wide * scale) / 2)} ${middle}${strokes.map(([x, y]) => `l${round(x * scale)} ${y}`).join('')}`;
  });
  return paths;
}

// Response time of each request, taller for slower, with the fault phase marked.
export function responseTrace(events: Pick<TimelineEvent, 'attemptNo' | 'durationMs' | 'phase'>[], width: number, height: number) {
  const middle = height - 30;
  const step = width / (events.length || 1);
  const wide = Math.min(34, step * 0.8);
  const slowest = Math.max(1, ...events.map((event) => event.durationMs ?? 0));
  const spike = (index: number) => {
    const ms = events[index].durationMs;
    if (ms == null) return '';
    const tall = 8 + (ms / slowest) * (middle - 20);
    return `l${round(wide * 0.3)} ${round(-tall)}l${round(wide * 0.47)} ${round(tall * 1.2)}l${round(wide * 0.23)} ${round(-tall * 0.2)}`;
  };
  const start = (index: number) => round(index * step + (step - wide) / 2);
  const isFault = (index: number) => events[index].phase === 'fault';
  const indexes = events.map((_, index) => index);
  const faults = events.filter((event) => event.phase === 'fault');

  const times = events.flatMap((event) => event.durationMs ?? []);
  const slow = times.length === 0 ? 'no times recorded' : times.length > 10 ? `${Math.min(...times)} to ${Math.max(...times)} ms` : `${joinWords(times.map(String))} ms`;
  return {
    middle,
    line: `M0 ${middle}${indexes.map((index) => `L${start(index)} ${middle}${spike(index)}`).join('')}L${width} ${middle}`,
    fault: indexes.filter(isFault).map((index) => `M${start(index)} ${middle}${spike(index)}`).join(''),
    bands: indexes.filter(isFault).map((index) => ({ x: round(index * step), width: round(step) })),
    label: `Response time of ${plural(events.length, 'request')}: ${slow}.${faults.length ? ` The fault phase is ${attempts(faults)}.` : ''}`,
  };
}
