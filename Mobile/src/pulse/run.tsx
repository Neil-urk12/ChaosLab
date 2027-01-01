import { useRouter } from 'expo-router';
import { useState } from 'react';
import { StyleSheet, View } from 'react-native';

import type { RunFinding } from '@web/api';
import { scoreChange } from '@web/compare';
import { outcomeLabels } from '@web/findings';
import { score, scoreLabel } from '@web/format';
import { feedResult, feedResultStyles, runLabel } from '@web/runs';
import { faultLabels } from '@web/scenarios';

import { endpointOf, resultTone, runFields, runWhen, scoreTone } from '@/lib/describe';
import { OUTCOMES, changeText, countOutcomes, lowerFirst } from '@/lib/results';
import { isActive, type RunResults } from '@/lib/run';

import { Beats } from './drawings';
import { BigScore, Block, Fields, Heading, Item, Page, Segments, Txt, toneColor, usePulse } from './ui';

const TABS = [
  ['findings', 'Findings'],
  ['scenarios', 'Scenarios'],
  ['details', 'Details'],
] as const;

export function Run({ run, findings, scenarios, here, load }: RunResults) {
  const router = useRouter();
  const [tab, setTab] = useState<(typeof TABS)[number][0]>('findings');
  const active = run ? isActive(run) : false;
  const coverage = run?.evidenceCoverage == null ? null : score(run.evidenceCoverage);

  return (
    <Page title={run ? runLabel(run) : 'Run'} sub={run ? runWhen(run) : undefined} load={load}>
      {run ? (
        <>
          <Block>
            {run.score == null ? (
              <BigScore
                value={score(null)}
                label={active ? 'No score yet' : 'Not scored'}
                tone="none"
                note={active ? 'Scored when the run finishes. Pull down to refresh.' : 'A run is scored only when every scenario ran.'}
              />
            ) : (
              <BigScore
                value={score(run.score)}
                label={scoreLabel(run.score)}
                tone={scoreTone(run.score)}
                note={run.previous ? changeText(scoreChange(run.previous.score, run.score), runLabel(run.previous)) : null}
              />
            )}
            {run.failureMessage ? <Txt color="bad">{run.failureMessage}</Txt> : null}
          </Block>

          <Beats scenarios={scenarios} />

          <Block gap={10}>
            <Outcomes findings={findings} />
            {coverage == null ? null : (
              <Txt size={13} line={19} color="dim">
                {`${coverage}% of the checks that applied could be judged.${coverage === '100' ? '' : ' The rest were inconclusive.'}`}
              </Txt>
            )}
          </Block>

          <Block>
            <Segments role="tab" label="Parts of the run" options={TABS} value={tab} onChange={setTab} />
          </Block>

          {tab === 'findings' ? (
            <>
              {findings.length === 0 ? (
                <Block>
                  <Txt color="dim">{active ? 'No findings yet.' : 'This run produced no findings.'}</Txt>
                </Block>
              ) : null}
              {OUTCOMES.map((outcome) => [outcome, findings.filter((finding) => finding.outcome === outcome)] as const)
                .filter(([, group]) => group.length)
                .map(([outcome, group]) => (
                  <Block key={outcome} gap={2}>
                    <Heading right={group.length}>{outcomeLabels[outcome]}</Heading>
                    {group.map((finding, index) => (
                      <Item
                        key={finding.id}
                        tone={resultTone(outcome)}
                        title={finding.summary}
                        sub={`${endpointOf(finding)}, ${lowerFirst(finding.severity)}`}
                        last={index === group.length - 1}
                        onPress={() => router.push(`${here}/findings/${finding.id}`)}
                      />
                    ))}
                  </Block>
                ))}
            </>
          ) : null}

          {/* shortcut: every scenario renders at once (a run has at most a few hundred); switch to a FlatList if runs grow past that. */}
          {tab === 'scenarios' ? (
            <Block gap={2}>
              <Heading right={scenarios.length}>Scenarios</Heading>
              {scenarios.length === 0 ? <Txt color="dim">No scenario has started yet.</Txt> : null}
              {scenarios.map((scenario, index) => {
                const result = feedResult(scenario);
                return (
                  <Item
                    key={scenario.executionId}
                    tone={resultTone(result)}
                    title={faultLabels[scenario.scenarioType]}
                    sub={`${feedResultStyles[result][0]}, ${endpointOf(scenario)}`}
                    last={index === scenarios.length - 1}
                    onPress={() => router.push(`${here}/scenarios/${scenario.executionId}`)}
                  />
                );
              })}
            </Block>
          ) : null}

          {tab === 'details' ? (
            <Block>
              <Fields rows={runFields(run)} />
            </Block>
          ) : null}
        </>
      ) : null}
    </Page>
  );
}

// How many findings had each outcome, as a bar and in words.
function Outcomes({ findings }: { findings: RunFinding[] }) {
  const theme = usePulse();
  const counts = countOutcomes(findings);
  const present = OUTCOMES.filter((outcome) => counts[outcome]);
  if (!present.length) return null;
  const words = { Failed: 'failed', Degraded: 'degraded', Passed: 'passed', Inconclusive: 'inconclusive', NotApplicable: 'not applicable' };
  return (
    <View accessible style={styles.outcomes}>
      <View style={styles.bar}>
        {present.map((outcome) => (
          <View key={outcome} style={[styles.part, { flex: counts[outcome], backgroundColor: toneColor(theme, resultTone(outcome)) }]} />
        ))}
      </View>
      <View style={styles.legend}>
        {present.map((outcome) => (
          <View key={outcome} style={styles.key}>
            <View style={[styles.dot, { backgroundColor: toneColor(theme, resultTone(outcome)) }]} />
            <Txt size={12} line={18}>{`${counts[outcome]} ${words[outcome]}`}</Txt>
          </View>
        ))}
      </View>
    </View>
  );
}

const styles = StyleSheet.create({
  outcomes: { gap: 10 },
  bar: { flexDirection: 'row', gap: 3 },
  part: { height: 8, borderRadius: 4, minWidth: 4 },
  legend: { flexDirection: 'row', flexWrap: 'wrap', columnGap: 10, rowGap: 4 },
  key: { flexDirection: 'row', alignItems: 'center', gap: 4 },
  dot: { width: 8, height: 8, borderRadius: 4 },
});
