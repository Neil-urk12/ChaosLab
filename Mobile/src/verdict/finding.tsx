import { useRouter } from 'expo-router';
import { useEffect, useRef, useState } from 'react';
import { FlatList, Pressable, StyleSheet, View, useWindowDimensions, type NativeScrollEvent, type NativeSyntheticEvent } from 'react-native';
import { useReducedMotion } from 'react-native-reanimated';
import { useSafeAreaInsets } from 'react-native-safe-area-context';

import type { RunFinding } from '@web/api';
import { outcomeLabels } from '@web/findings';
import { runLabel } from '@web/runs';

import { endpointOf, evidenceOf, findingSource, resultTone } from '@/lib/describe';
import { lowerFirst, plural, targetAnswer, timing } from '@/lib/results';
import { eventsOf, type RunResults } from '@/lib/run';
import { subjectCode } from '@/lib/verdict';

import { LinkRow, Page, Say, Section, Txt, useVerdict } from './ui';

type Props = RunResults & { finding?: RunFinding };

// The failed and degraded findings are stepped through one at a time; any other finding stands alone.
export function Finding(props: Props) {
  return props.finding && props.problems.some((row) => row.id === props.finding!.id) ? <Pager {...props} finding={props.finding} /> : <FindingPage {...props} />;
}

function Pager(props: Props & { finding: RunFinding }) {
  const { problems, finding } = props;
  const { width } = useWindowDimensions();
  const theme = useVerdict();
  const insets = useSafeAreaInsets();
  const reduceMotion = useReducedMotion();
  const list = useRef<FlatList<RunFinding>>(null);
  const [current, setCurrent] = useState(finding.id);
  // By id, so a refresh that reorders the findings keeps the one in view.
  const index = Math.max(0, problems.findIndex((row) => row.id === current));
  const [first] = useState(index);
  // The finding a button is still scrolling to. On Android a second tap ends the first scroll halfway, and that end must
  // not count as a swipe back to the page it stopped at.
  const goal = useRef<string | null>(null);

  // Follows the buttons and a changed order; after a swipe the list is already there.
  useEffect(() => {
    list.current?.scrollToOffset({ offset: index * width, animated: !reduceMotion });
  }, [index, width, reduceMotion]);

  const step = (label: string, target: number) => {
    const disabled = !problems[target];
    return (
      <Pressable
        accessibilityRole="button"
        accessibilityLabel={`${label} finding`}
        accessibilityState={{ disabled }}
        disabled={disabled}
        onPress={() => {
          const { id } = problems[target];
          goal.current = reduceMotion ? null : id;
          setCurrent(id);
        }}
        style={({ pressed }) => [styles.step, pressed && styles.pressed]}>
        <Txt weight={disabled ? 600 : 700} color={disabled ? 'dim' : 'ink'}>
          {label}
        </Txt>
      </Pressable>
    );
  };

  return (
    <View style={[styles.screen, { backgroundColor: theme.background }]}>
      <FlatList
        ref={list}
        style={styles.screen}
        data={problems}
        horizontal
        pagingEnabled
        showsHorizontalScrollIndicator={false}
        keyExtractor={(row) => row.id}
        getItemLayout={(_, at) => ({ length: width, offset: width * at, index: at })}
        initialScrollIndex={first}
        initialNumToRender={1}
        windowSize={3}
        extraData={props}
        onScrollBeginDrag={() => {
          goal.current = null;
        }}
        onMomentumScrollEnd={(event: NativeSyntheticEvent<NativeScrollEvent>) => {
          const row = problems[Math.round(event.nativeEvent.contentOffset.x / width)];
          if (!row || (goal.current && goal.current !== row.id)) return;
          goal.current = null;
          setCurrent(row.id);
        }}
        renderItem={({ item, index: at }) => (
          <View
            style={{ width }}
            // Only the page in view is read out.
            accessibilityElementsHidden={at !== index}
            importantForAccessibility={at === index ? 'auto' : 'no-hide-descendants'}>
            <FindingPage {...props} finding={item} inset={false} front={at === index} />
          </View>
        )}
      />
      <View style={[styles.pager, { borderColor: theme.line, paddingBottom: insets.bottom + 4 }]}>
        {step('Previous', index - 1)}
        <Txt size={15} color="dim" accessibilityLiveRegion="polite">
          {`${index + 1} of ${problems.length}`}
        </Txt>
        {step('Next', index + 1)}
      </View>
    </View>
  );
}

function FindingPage({ run, finding, here, load, inset, front }: Props & { inset?: boolean; front?: boolean }) {
  const router = useRouter();
  if (!finding) return <Page tone="none" nav="Finding" load={load} />;

  const tone = resultTone(finding.outcome);
  const evidence = evidenceOf(finding);
  const events = eventsOf(run, finding.executionId);
  const faults = events.filter((event) => event.phase === 'fault');
  const did = subjectCode(finding.summary, targetAnswer(faults), events.some((event) => event.phase === 'readBack'));
  const time = timing(faults);
  const known = [
    did ? evidence.observed : null,
    evidence.alsoObserved,
    evidence.detail,
    evidence.invariantViolated ? 'A developer invariant was violated.' : null,
    evidence.suggests,
    evidence.notProven ? `Not proven: ${lowerFirst(evidence.notProven)}` : null,
    ...evidence.facts.map((fact) => `${fact.label}: ${fact.value}`),
  ].filter((line) => line != null);

  return (
    <Page
      bleed
      tone={tone}
      inset={inset}
      front={front}
      nav={[outcomeLabels[finding.outcome], lowerFirst(finding.severity), run && runLabel(run)].filter(Boolean).join(', ')}
      load={load}
      head={
        <>
          <Say on={tone} size={30}>
            {finding.summary}
          </Say>
          <Txt weight={600} on={tone}>
            {endpointOf(finding)}
          </Txt>
          <Txt size={15} line={21} on={tone}>
            {findingSource(finding)}
          </Txt>
        </>
      }>
      <Halves
        should={evidence.expected}
        did={did ?? evidence.observed}
        big={did !== null}
        note={did ? [faults.length > 1 && plural(faults.length, 'request'), time && `in ${time}`, 'during the fault'].filter(Boolean).join(', ') : null}
      />
      <View style={styles.body}>
        <Section title="Change this">
          {finding.recommendation ? (
            <>
              <Txt size={17} line={24} weight={600}>
                {finding.recommendation.title}
              </Txt>
              <Txt>{finding.recommendation.text}</Txt>
            </>
          ) : (
            <Txt>No recommendation for this finding.</Txt>
          )}
        </Section>
        {known.length || evidence.empty ? (
          <Section title="What we know">
            {evidence.empty ? <Txt>No evidence was recorded for this finding.</Txt> : null}
            {known.map((line, index) => (
              <Txt key={index}>{line}</Txt>
            ))}
          </Section>
        ) : null}
        {finding.executionId ? <LinkRow title="Requests in this scenario" onPress={() => router.push(`${here}/scenarios/${finding.executionId}`)} /> : null}
      </View>
    </Page>
  );
}

// What the target should have done beside what it did. Either half is left out when nothing was recorded for it.
function Halves({ should, did, big, note }: { should?: string; did?: string | null; big: boolean; note: string | null }) {
  const theme = useVerdict();
  if (!should && !did) return null;
  return (
    <View style={styles.halves}>
      {should ? (
        <View accessible style={[styles.half, styles.should, { backgroundColor: theme.panel }]}>
          <Txt size={15} line={21} weight={700}>
            Should
          </Txt>
          <Txt size={15} line={21}>
            {should}
          </Txt>
        </View>
      ) : null}
      {did ? (
        <View accessible style={[styles.half, { backgroundColor: theme.text }]}>
          <Txt size={15} line={21} weight={600} color="background">
            Did
          </Txt>
          <Txt size={big ? 48 : 15} line={big ? 54 : 21} weight={big ? 800 : 400} color="background" maxFontSizeMultiplier={big ? 1.3 : undefined}>
            {did}
          </Txt>
          {note ? (
            <Txt size={14} line={20} color="background">
              {note}
            </Txt>
          ) : null}
        </View>
      ) : null}
    </View>
  );
}

const styles = StyleSheet.create({
  screen: { flex: 1 },
  pressed: { opacity: 0.6 },
  pager: { flexDirection: 'row', alignItems: 'center', borderTopWidth: 1, paddingHorizontal: 8, paddingTop: 4 },
  step: { flex: 1, minHeight: 52, alignItems: 'center', justifyContent: 'center' },
  body: { gap: 26, paddingHorizontal: 24, paddingTop: 26, paddingBottom: 24 },
  halves: { flexDirection: 'row' },
  half: { flex: 1, gap: 4, paddingHorizontal: 18, paddingTop: 18, paddingBottom: 20 },
  should: { flex: 1.35, paddingLeft: 24 },
});
