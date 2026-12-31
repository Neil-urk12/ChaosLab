import { useRouter } from 'expo-router';
import { StyleSheet, View } from 'react-native';

import type { FeedRow, TimelineEvent } from '@web/api';
import { outcomeLabels } from '@web/findings';
import { PLACEHOLDER } from '@web/format';
import { feedResult, feedResultStyles, preciseClock, runLabel } from '@web/runs';
import { faultLabels } from '@web/scenarios';

import { floods } from '@/constants/theme';
import { endpointOf, noTimelineText, resultTone, scenarioWhen } from '@/lib/describe';
import { attempts, outcomeText, plural, stages, statusText, targetAnswer } from '@/lib/results';
import { eventsOf, type RunResults } from '@/lib/run';
import { scenarioSentence } from '@/lib/verdict';

import { LinkRow, More, Page, Say, Section, Txt, useVerdict } from './ui';

const phaseTitles = { baseline: 'Before the fault', fault: 'During the fault', recovery: 'After the fault', readBack: 'Read-back' };

export function Scenario({ run, scenario, findings, here, load }: RunResults & { scenario?: FeedRow }) {
  const router = useRouter();
  if (!scenario) return <Page tone="none" nav="Scenario" load={load} />;

  const result = feedResult(scenario);
  const tone = resultTone(result);
  const events = eventsOf(run, scenario.executionId);
  // Findings of one scenario often share a recommendation; each is said once.
  const changes = [...new Map(findings.flatMap(({ recommendation }) => (recommendation ? [[recommendation.title, recommendation.text] as const] : [])))];

  return (
    <Page
      bleed
      tone={tone}
      nav={[feedResultStyles[result][0], run && runLabel(run)].filter(Boolean).join(', ')}
      load={load}
      head={
        <>
          <Say on={tone} size={34}>
            {scenarioSentence(result, feedResultStyles[result][0], scenario.scenarioType, faultLabels[scenario.scenarioType])}
          </Say>
          <Txt weight={600} on={tone}>
            {endpointOf(scenario)}
          </Txt>
          <Txt size={15} line={21} on={tone}>
            {scenarioWhen(scenario)}
          </Txt>
        </>
      }>
      {stages(events).map((stage, index) => (
        <Step key={index} phase={stage.phase} events={stage.events} />
      ))}
      <View style={styles.body}>
        {scenario.failureReason ? (
          <Section title="Why it stopped">
            <Txt>{scenario.failureReason}</Txt>
          </Section>
        ) : null}
        {changes.length ? (
          <Section title="Change this">
            {changes.map(([title, text]) => (
              <View key={title} style={styles.change}>
                <Txt size={17} line={24} weight={600}>
                  {title}
                </Txt>
                <Txt>{text}</Txt>
              </View>
            ))}
          </Section>
        ) : null}
        <Section title="Findings">
          {findings.length === 0 ? <Txt>{scenario.findings[0]?.summary ?? 'This scenario produced no finding.'}</Txt> : null}
          {findings.map((finding) => (
            <LinkRow key={finding.id} title={finding.summary} sub={outcomeLabels[finding.outcome]} onPress={() => router.push(`${here}/findings/${finding.id}`)} />
          ))}
        </Section>
        {events.length ? (
          <More label={`All ${plural(events.length, 'request')}`}>
            {events.map((event) => (
              <Request key={event.id} event={event} />
            ))}
          </More>
        ) : (
          <Txt size={15} line={22} color="dim">
            {noTimelineText(scenario)}
          </Txt>
        )}
      </View>
    </Page>
  );
}

// One phase of the scenario and what the target answered in it; the fault phase is set in yellow.
function Step({ phase, events }: { phase: TimelineEvent['phase']; events: TimelineEvent[] }) {
  const theme = useVerdict();
  const on = phase === 'fault' ? 'warn' : undefined;
  const answer = targetAnswer(events);
  const which = attempts(events);
  return (
    <View accessible style={[styles.step, { backgroundColor: on ? floods.warn[0] : theme.background, borderColor: theme.line }]}>
      <View style={styles.stepText}>
        <Txt size={18} line={24} weight={700} on={on}>
          {phase ? phaseTitles[phase] : 'Other requests'}
        </Txt>
        <Txt size={15} line={22} on={on}>
          {`${which.charAt(0).toUpperCase()}${which.slice(1)}. ${answer.note}`}
        </Txt>
      </View>
      {/* Several answers do not fit in one large number. */}
      {answer.code ? (
        <Txt size={answer.code.length > 3 ? 24 : 52} line={answer.code.length > 3 ? 32 : 58} weight={800} on={on} maxFontSizeMultiplier={1.3} style={styles.code}>
          {answer.code}
        </Txt>
      ) : null}
    </View>
  );
}

function Request({ event }: { event: TimelineEvent }) {
  const theme = useVerdict();
  return (
    <View accessible style={[styles.request, { borderColor: theme.line }]}>
      <Txt line={22} weight={600}>
        {`Attempt ${event.attemptNo}, ${event.durationMs == null ? PLACEHOLDER : `${event.durationMs} ms`}`}
      </Txt>
      <Txt size={14} line={20} color="dim">
        {`${statusText(event)}. ${event.requestMethod} ${event.requestPath} at ${preciseClock(event.startedAt)}, ${outcomeText(event)}.`}
      </Txt>
    </View>
  );
}

const styles = StyleSheet.create({
  step: { flexDirection: 'row', flexWrap: 'wrap', alignItems: 'center', gap: 16, paddingHorizontal: 24, paddingVertical: 24, borderBottomWidth: 1 },
  stepText: { flexGrow: 1, flexShrink: 1, flexBasis: 180, gap: 4 },
  code: { letterSpacing: -1 },
  body: { gap: 28, paddingHorizontal: 24, paddingTop: 26, paddingBottom: 40 },
  change: { gap: 4 },
  request: { gap: 2, paddingVertical: 12, borderBottomWidth: 1 },
});
