import { useRouter } from 'expo-router';
import { StyleSheet, View } from 'react-native';

import type { FeedRow, TimelineEvent } from '@web/api';
import { outcomeLabels } from '@web/findings';
import { PLACEHOLDER } from '@web/format';
import { feedResult, feedResultStyles, preciseClock } from '@web/runs';
import { faultLabels } from '@web/scenarios';

import { endpointOf, noTimelineText, resultTone, scenarioWhen } from '@/lib/describe';
import { aboutRecovery, attempts, lowerFirst, outcomeText, recoveryTone, requestFailed, stages, statusText } from '@/lib/results';
import { eventsOf, type RunResults } from '@/lib/run';

import { ResponseTrace } from './drawings';
import { Block, Heading, Item, Page, Txt, usePulse } from './ui';

const phaseTitles = { baseline: 'Baseline', fault: 'During the fault', recovery: 'Recovery', readBack: 'Read-back' };

export function Scenario({ run, scenario, findings, here, load }: RunResults & { scenario?: FeedRow }) {
  const router = useRouter();
  const events = eventsOf(run, scenario?.executionId);
  const result = scenario ? feedResult(scenario) : 'Evaluating';
  const faults = events.filter((event) => event.phase === 'fault');
  const hasBaseline = events.some((event) => event.phase === 'baseline');
  // A finding about the recovery also judged how slow it was, which its status alone does not show.
  const judged = findings.find((finding) => finding.outcome !== 'Passed' && aboutRecovery(finding.summary, events));
  return (
    <Page title={scenario ? faultLabels[scenario.scenarioType] : 'Scenario'} sub={scenario ? endpointOf(scenario) : undefined} load={load}>
      {scenario ? (
        <>
          <Block>
            <View style={styles.pills}>
              <Txt size={13} line={18} weight={600} color={resultTone(result)}>
                {feedResultStyles[result][0]}
              </Txt>
              <Txt size={13} line={18} color="dim">
                {scenarioWhen(scenario)}
              </Txt>
            </View>
            {scenario.findings[0] ? (
              <Txt size={20} line={27} weight={600} accessibilityRole="header">
                {scenario.findings[0].summary}
              </Txt>
            ) : (
              <Txt color="dim">This scenario produced no finding.</Txt>
            )}
            {scenario.failureReason ? <Txt line={22}>{scenario.failureReason}</Txt> : null}
          </Block>

          {events.length ? (
            <>
              <View style={styles.trace}>
                <ResponseTrace events={events} tone={resultTone(result)} />
                <View style={styles.captions}>
                  <Txt size={12} line={16} color="dim">
                    Taller means slower
                  </Txt>
                  {faults.length ? (
                    <Txt size={12} line={16} color="dim">
                      {`Fault phase: ${attempts(faults)}`}
                    </Txt>
                  ) : null}
                </View>
              </View>
              <Block gap={20}>
                {stages(events).map((stage, index) => (
                  <View key={index}>
                    <Txt size={14} line={20} weight={600} color={stage.phase === 'fault' ? 'warn' : stage.phase !== 'recovery' ? 'dim' : judged ? resultTone(judged.outcome) : recoveryTone(stage.events, hasBaseline)} accessibilityRole="header">
                      {stage.phase ? phaseTitles[stage.phase] : 'Other requests'}
                    </Txt>
                    {stage.events.map((event) => (
                      <Request key={event.id} event={event} />
                    ))}
                  </View>
                ))}
              </Block>
            </>
          ) : (
            <Block>
              <Txt size={14} line={21} color="dim">
                {noTimelineText(scenario)}
              </Txt>
            </Block>
          )}

          {findings.length ? (
            <Block gap={2}>
              <Heading right={findings.length}>Findings</Heading>
              {findings.map((finding, index) => (
                <Item
                  key={finding.id}
                  tone={resultTone(finding.outcome)}
                  title={finding.summary}
                  sub={[outcomeLabels[finding.outcome], finding.recommendation && `what to change: ${lowerFirst(finding.recommendation.title)}`].filter(Boolean).join(', ')}
                  last={index === findings.length - 1}
                  onPress={() => router.push(`${here}/findings/${finding.id}`)}
                />
              ))}
            </Block>
          ) : null}
        </>
      ) : null}
    </Page>
  );
}

function Request({ event }: { event: TimelineEvent }) {
  const theme = usePulse();
  return (
    <View accessible style={[styles.request, { borderColor: theme.line }]}>
      <View style={styles.answer}>
        <Txt style={styles.grow}>{`Attempt ${event.attemptNo}`}</Txt>
        <Txt size={17} weight={700} color={requestFailed(event) ? 'bad' : 'text'}>
          {event.upstreamStatusCode ?? event.clientStatusCode ?? PLACEHOLDER}
        </Txt>
        <Txt size={14} color="dim" style={styles.time}>
          {event.durationMs == null ? PLACEHOLDER : `${event.durationMs} ms`}
        </Txt>
      </View>
      <Txt size={13} line={18} color="dim">
        {`${statusText(event)}. ${event.requestMethod} ${event.requestPath} at ${preciseClock(event.startedAt)}, ${outcomeText(event)}.`}
      </Txt>
    </View>
  );
}

const styles = StyleSheet.create({
  pills: { flexDirection: 'row', flexWrap: 'wrap', columnGap: 14 },
  trace: { gap: 8 },
  captions: { flexDirection: 'row', flexWrap: 'wrap', justifyContent: 'space-between', columnGap: 12, paddingHorizontal: 20 },
  request: { gap: 2, paddingVertical: 10, borderBottomWidth: 1 },
  answer: { flexDirection: 'row', alignItems: 'center', gap: 12 },
  grow: { flex: 1 },
  time: { minWidth: 60, textAlign: 'right' },
});
