import { useRouter } from 'expo-router';
import { StyleSheet, View } from 'react-native';
import Svg, { Path } from 'react-native-svg';

import type { RunFinding, TimelineEvent } from '@web/api';
import { outcomeLabels } from '@web/findings';
import { runLabel } from '@web/runs';

import type { Tone } from '@/constants/theme';
import { endpointOf, evidenceOf, findingSource, resultTone } from '@/lib/describe';
import { aboutRecovery, lowerFirst, maybeAboutReadBack, targetAnswer } from '@/lib/results';
import { eventsOf, type RunResults } from '@/lib/run';

import { Block, Fields, Heading, LinkRow, Page, Txt, toneColor, usePulse } from './ui';

export function Finding({ run, finding, problems, here, load }: RunResults & { finding?: RunFinding }) {
  const router = useRouter();
  const events = eventsOf(run, finding?.executionId);
  const position = problems.findIndex((row) => row.id === finding?.id);
  return (
    <Page title={position < 0 ? 'Finding' : `Finding ${position + 1} of ${problems.length}`} sub={run ? runLabel(run) : undefined} load={load}>
      {finding ? (
        <>
          <Block>
            <View style={styles.pills}>
              <Txt size={13} line={18} weight={600} color={resultTone(finding.outcome)}>
                {outcomeLabels[finding.outcome]}
              </Txt>
              <Txt size={13} line={18} weight={600}>
                {finding.severity}
              </Txt>
            </View>
            <Txt size={24} line={31} weight={700} accessibilityRole="header">
              {finding.summary}
            </Txt>
            <Txt weight={600} color="ink">
              {endpointOf(finding)}
            </Txt>
            <Txt size={13} line={19} color="dim">
              {findingSource(finding)}
            </Txt>
          </Block>
          <Phases events={events} tone={resultTone(finding.outcome)} subject={subjectOf(finding, events)} />
          <Evidence finding={finding} />
          {finding.recommendation ? (
            <Recommendation {...finding.recommendation} />
          ) : (
            <Block>
              <Txt size={14} color="dim">
                No recommendation for this finding.
              </Txt>
            </Block>
          )}
          {finding.executionId ? (
            <Block>
              <LinkRow label={events.length ? 'See the request timeline' : 'See the scenario'} onPress={() => router.push(`${here}/scenarios/${finding.executionId}`)} />
            </Block>
          ) : null}
        </>
      ) : null}
    </Page>
  );
}

// The phase a finding is about; null when it can be about a read-back, which has no column of its own.
function subjectOf({ outcome, summary }: RunFinding, events: TimelineEvent[]) {
  if (maybeAboutReadBack(summary, events)) return null;
  return outcome !== 'Passed' && aboutRecovery(summary, events) ? 'recovery' : 'fault';
}

// What the target answered before, during and after the fault, from the stored requests alone: without a request in
// the fault phase there is nothing to compare, and a phase without requests is left out. Only the phase that the finding
// is about, `subject`, has its color.
function Phases({ events, tone, subject }: { events: TimelineEvent[]; tone: Tone; subject: 'fault' | 'recovery' | null }) {
  const theme = usePulse();
  const phases = (
    [
      ['baseline', 'Before'],
      ['fault', 'During fault'],
      ['recovery', 'After'],
    ] as const
  )
    .map(([phase, label]) => ({ phase, label, events: events.filter((event) => event.phase === phase) }))
    .filter((group) => group.events.length);
  if (!phases.some((group) => group.phase === 'fault')) return null;
  return (
    <View style={styles.phases}>
      {phases.map(({ phase, label, events: requests }) => {
        const answer = targetAnswer(requests);
        const colored = phase === subject;
        return (
          <View key={phase} accessible style={styles.phase}>
            <Svg width="100%" height={92} viewBox="0 0 116 92" accessible={false}>
              <Path
                d={phase === 'fault' ? 'M0 58H34l12-46 18 76 12-30H116' : 'M0 58H40l8-16 12 28 8-12H116'}
                fill="none"
                stroke={colored ? toneColor(theme, tone) : theme.strong}
                strokeWidth={colored ? 3.5 : 2.5}
                strokeLinecap="round"
                strokeLinejoin="round"
              />
            </Svg>
            <Txt size={13} line={18} color="dim">
              {label}
            </Txt>
            <Txt size={20} line={26} weight={700} color={colored ? tone : 'text'}>
              {answer.code ?? 'None'}
            </Txt>
            <Txt size={13} line={18} color="dim">
              {answer.note}
            </Txt>
          </View>
        );
      })}
    </View>
  );
}

function Evidence({ finding }: { finding: RunFinding }) {
  const evidence = evidenceOf(finding);
  const section = (title: string, text?: string) =>
    text ? (
      <Block>
        <Heading>{title}</Heading>
        <Txt line={22}>{text}</Txt>
      </Block>
    ) : null;
  if (evidence.empty)
    return (
      <Block>
        <Txt color="dim">No evidence was recorded for this finding.</Txt>
      </Block>
    );
  return (
    <>
      {section('Expected', evidence.expected)}
      {section('Observed', evidence.observed)}
      {section('Also observed', evidence.alsoObserved)}
      {section('Detail', evidence.detail)}
      {evidence.invariantViolated ? (
        <Block>
          <Txt color="bad">A developer invariant was violated.</Txt>
        </Block>
      ) : null}
      {evidence.facts.length ? (
        <Block gap={2}>
          <Heading>Evidence</Heading>
          <Fields rows={evidence.facts.map((fact) => [fact.label, fact.value])} />
        </Block>
      ) : null}
      {evidence.suggests || evidence.notProven ? (
        <Block>
          <Heading>What it suggests</Heading>
          {evidence.suggests ? <Txt line={22}>{evidence.suggests}</Txt> : null}
          {evidence.notProven ? (
            <Txt size={14} line={21} color="dim">
              {`Not proven: ${lowerFirst(evidence.notProven)}`}
            </Txt>
          ) : null}
        </Block>
      ) : null}
    </>
  );
}

function Recommendation({ title, text }: { title: string; text: string }) {
  const theme = usePulse();
  return (
    <View style={[styles.fix, { backgroundColor: theme.tint }]}>
      <Txt size={13} line={18} weight={600} color="ink">
        How to fix it
      </Txt>
      <Txt size={18} line={25} weight={600} accessibilityRole="header">
        {title}
      </Txt>
      <Txt size={14} line={21}>
        {text}
      </Txt>
    </View>
  );
}

const styles = StyleSheet.create({
  pills: { flexDirection: 'row', flexWrap: 'wrap', gap: 14 },
  phases: { flexDirection: 'row', paddingHorizontal: 20 },
  phase: { flex: 1, paddingRight: 8 },
  fix: { gap: 8, marginHorizontal: 20, padding: 18, borderRadius: 12 },
});
