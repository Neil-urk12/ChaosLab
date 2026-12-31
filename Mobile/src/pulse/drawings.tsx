import { useEffect } from 'react';
import { StyleSheet, View, useWindowDimensions } from 'react-native';
import Animated, { useAnimatedProps, useSharedValue, withTiming } from 'react-native-reanimated';
import Svg, { Circle, Path, Rect } from 'react-native-svg';

import type { FeedRow, TimelineEvent } from '@web/api';
import { score } from '@web/format';

import type { Tone } from '@/constants/theme';
import { beatRow, scoreTone } from '@/lib/describe';
import { beatPaths, beats, responseTrace, scoreLine } from '@/lib/pulse';
import { joinWords, plural } from '@/lib/results';

import { Txt, toneColor, usePulse } from './ui';

const AnimatedPath = Animated.createAnimatedComponent(Path);

const ROUND = { fill: 'none', strokeLinecap: 'round', strokeLinejoin: 'round' } as const;

// The score over the last runs, oldest first. The line draws itself once, when the screen opens: a refresh changes
// the path but not `drawn`. With Reduce Motion on, withTiming jumps to the end.
export function ScoreLine({ scores, from, to }: { scores: number[]; from: string; to: string }) {
  const theme = usePulse();
  const { width } = useWindowDimensions();
  const height = 136;
  const { points, path, length, step } = scoreLine(scores, width, height);
  const drawn = useSharedValue(0);
  useEffect(() => {
    drawn.set(withTiming(1, { duration: 900 }));
  }, [drawn]);
  const animatedProps = useAnimatedProps(() => ({ strokeDashoffset: length * (1 - drawn.get()) }));

  if (!points.length) return null;
  const last = points.length - 1;
  const spoken = scores.length > 12 ? `from ${score(Math.min(...scores))} to ${score(Math.max(...scores))}, last ${score(scores[last])}` : joinWords(scores.map(score));
  return (
    <View>
      <View accessible accessibilityRole="image" accessibilityLabel={`Score of ${plural(scores.length, 'run')}, oldest first: ${spoken}`}>
        <Svg width={width} height={height}>
          {/* The gap is longer than the line, so a finished line has no break in it. */}
          <AnimatedPath {...ROUND} d={path} stroke={theme.accent} strokeWidth={3} strokeDasharray={[length, length + 10]} animatedProps={animatedProps} />
          {points.map((point, index) =>
            index === last ? (
              <Circle key={index} cx={point.x} cy={point.y} r={7} fill={toneColor(theme, scoreTone(scores[index]))} stroke={theme.background} strokeWidth={3} />
            ) : step >= 14 ? (
              <Circle key={index} cx={point.x} cy={point.y} r={4} fill={theme.background} stroke={theme.accent} strokeWidth={2.5} />
            ) : null,
          )}
        </Svg>
        {step >= 28
          ? points.slice(0, -1).map((point, index) => (
              <Txt key={index} size={12} line={16} weight={600} color="dim" maxFontSizeMultiplier={1.2} style={[styles.value, { left: point.x - 20, top: point.y - 28 }]}>
                {score(scores[index])}
              </Txt>
            ))
          : null}
      </View>
      <View style={styles.ends}>
        <Txt size={12} line={16} color="dim">
          {scores.length > 1 ? from : ''}
        </Txt>
        <Txt size={12} line={16} color="dim">
          {to}
        </Txt>
      </View>
    </View>
  );
}

// One beat per scenario: tall for a fail, medium for degraded, small for a pass, a dot for the rest.
export function Beats({ scenarios }: { scenarios: FeedRow[] }) {
  const theme = usePulse();
  const { width } = useWindowDimensions();
  const { beats: list, label } = beats(scenarios.map(beatRow), width);
  const paths = beatPaths(list, width, 66);
  const strokes = [
    ['dot', theme.idle, 5],
    ['pass', theme.good, 2],
    ['degraded', theme.warn, 2.6],
    ['fail', theme.bad, 3],
  ] as const;
  if (!list.length) return null;
  return (
    <View accessible accessibilityRole="image" accessibilityLabel={label}>
      <Svg width={width} height={112}>
        <Path d={`M0 66H${width}`} stroke={theme.strong} strokeWidth={2} />
        {strokes.map(([beat, color, strokeWidth]) => (paths[beat] ? <Path key={beat} {...ROUND} d={paths[beat]} stroke={color} strokeWidth={strokeWidth} /> : null))}
      </Svg>
    </View>
  );
}

// The response time of each request of a scenario. `tone` is the scenario's result, used for the fault phase.
export function ResponseTrace({ events, tone }: { events: TimelineEvent[]; tone: Tone }) {
  const theme = usePulse();
  const { width } = useWindowDimensions();
  const height = 130;
  const trace = responseTrace(events, width, height);
  return (
    <View accessible accessibilityRole="image" accessibilityLabel={trace.label}>
      <Svg width={width} height={height}>
        {trace.bands.map((band, index) => (
          <Rect key={index} x={band.x} y={0} width={band.width} height={height} fill={theme.tint} />
        ))}
        <Path {...ROUND} d={trace.line} stroke={theme.accent} strokeWidth={3} />
        {trace.fault ? <Path {...ROUND} d={trace.fault} stroke={toneColor(theme, tone)} strokeWidth={3.5} /> : null}
      </Svg>
    </View>
  );
}

const styles = StyleSheet.create({
  value: { position: 'absolute', width: 40, textAlign: 'center' },
  ends: { flexDirection: 'row', flexWrap: 'wrap', justifyContent: 'space-between', gap: 8, paddingHorizontal: 20 },
});
