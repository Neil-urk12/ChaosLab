import { useRouter } from 'expo-router';
import { Pressable, StyleSheet, View } from 'react-native';

import type { FindingOutcome } from '@web/api';
import { scoreChange } from '@web/compare';
import { outcomeLabels } from '@web/findings';
import { score, scoreLabel } from '@web/format';
import { feedResult, feedResultStyles, runLabel } from '@web/runs';
import { faultLabels } from '@web/scenarios';

import { floods } from '@/constants/theme';
import { endpointOf, resultTone, runFields, scoreTone } from '@/lib/describe';
import { changeText, countOutcomes, lowerFirst, plural } from '@/lib/results';
import { isActive, type RunResults } from '@/lib/run';
import { groupFixes, runSentence } from '@/lib/verdict';

import { LinkRow, More, Page, Say, Section, Txt, useVerdict } from './ui';

export function Run({ run, findings, problems, scenarios, here, load }: RunResults) {
  const router = useRouter();
  const tone = scoreTone(run?.score);
  const counts = countOutcomes(findings);
  const fixes = groupFixes(problems);
  const active = run ? isActive(run) : false;
  const change = run?.previous ? changeText(scoreChange(run.previous.score, run.score), runLabel(run.previous)) : null;

  return (
    <Page
      tone={tone}
      nav={run ? runLabel(run) : 'Run'}
      load={load}
      head={
        run ? (
          <>
            <Say on={tone} size={34}>
              {runSentence(run.status, counts)}
            </Say>
            {run.score == null ? (
              <Txt weight={500} on={tone}>
                {active ? 'Scored when the run finishes. Pull down to refresh.' : 'Not scored: a run is scored only when every scenario ran.'}
              </Txt>
            ) : (
              <View accessible style={styles.score}>
                <Txt size={44} line={50} weight={800} on={tone} maxFontSizeMultiplier={1.5} style={styles.number}>
                  {score(run.score)}
                </Txt>
                <Txt weight={500} on={tone} style={styles.shrink}>
                  {[scoreLabel(run.score), change && lowerFirst(change)].filter(Boolean).join(', ')}
                </Txt>
              </View>
            )}
          </>
        ) : null
      }>
      {run ? (
        <>
          {run.failureMessage ? (
            <Section title="Runner error">
              <Txt>{run.failureMessage}</Txt>
            </Section>
          ) : null}

          {fixes.length ? (
            <Section title="Fix these first">
              {fixes.map((fix, index) => (
                <Fix
                  key={fix.id}
                  number={index + 1}
                  title={fix.title}
                  text={[outcomeLabels[fix.outcome], lowerFirst(fix.severity), fix.endpoint, fix.count > 1 && `${fix.count} findings`].filter(Boolean).join(', ')}
                  outcome={fix.outcome}
                  onPress={() => router.push(`${here}/findings/${fix.id}`)}
                />
              ))}
            </Section>
          ) : null}

          {counts.Passed ? (
            <Section title="Held up">
              <Txt>{`${plural(counts.Passed, 'check')} passed.`}</Txt>
            </Section>
          ) : null}

          {counts.Inconclusive || counts.NotApplicable ? (
            <Section title="Couldn't be judged">
              <Txt>
                {[
                  counts.Inconclusive && `${plural(counts.Inconclusive, 'check')} ${counts.Inconclusive === 1 ? 'was' : 'were'} inconclusive.`,
                  counts.NotApplicable && `${plural(counts.NotApplicable, 'check')} did not apply.`,
                  run.evidenceCoverage != null && `Evidence coverage is ${score(run.evidenceCoverage)}%.`,
                ]
                  .filter(Boolean)
                  .join(' ')}
              </Txt>
            </Section>
          ) : null}

          <View>
            {/* shortcut: a list renders every row at once (a run has at most a few hundred scenarios). */}
            <More label={scenarios.length ? `All ${plural(scenarios.length, 'scenario')}` : 'No scenario has started yet'}>
              {scenarios.map((scenario) => (
                <LinkRow
                  key={scenario.executionId}
                  title={faultLabels[scenario.scenarioType]}
                  sub={`${feedResultStyles[feedResult(scenario)][0]}, ${endpointOf(scenario)}`}
                  onPress={() => router.push(`${here}/scenarios/${scenario.executionId}`)}
                />
              ))}
            </More>
            {findings.length ? (
              <More label={`All ${plural(findings.length, 'finding')}`}>
                {findings.map((finding) => (
                  <LinkRow
                    key={finding.id}
                    title={finding.summary}
                    sub={`${outcomeLabels[finding.outcome]}, ${lowerFirst(finding.severity)}, ${endpointOf(finding)}`}
                    onPress={() => router.push(`${here}/findings/${finding.id}`)}
                  />
                ))}
              </More>
            ) : null}
          </View>

          <Txt size={14} line={21} color="dim">
            {runFields(run)
              .map(([label, value]) => `${label}: ${value}`)
              .join('\n')}
          </Txt>
        </>
      ) : null}
    </Page>
  );
}

function Fix({ number, title, text, outcome, onPress }: { number: number; title: string; text: string; outcome: FindingOutcome; onPress: () => void }) {
  const theme = useVerdict();
  const tone = resultTone(outcome);
  return (
    <Pressable accessibilityRole="button" onPress={onPress} style={({ pressed }) => [styles.fix, { borderColor: theme.line }, pressed && styles.pressed]}>
      <View style={[styles.circle, { backgroundColor: floods[tone][0] }]}>
        <Txt size={17} line={22} weight={700} on={tone} maxFontSizeMultiplier={1.3}>
          {number}
        </Txt>
      </View>
      <View style={styles.fixText}>
        <Txt size={17} line={23} weight={600}>
          {title}
        </Txt>
        <Txt size={14} line={21} color="dim">
          {text}
        </Txt>
      </View>
    </Pressable>
  );
}

const styles = StyleSheet.create({
  score: { flexDirection: 'row', alignItems: 'center', gap: 12 },
  number: { letterSpacing: -1.5 },
  shrink: { flexShrink: 1 },
  pressed: { opacity: 0.6 },
  fix: { flexDirection: 'row', gap: 14, paddingVertical: 14, borderBottomWidth: 1 },
  fixText: { flex: 1, gap: 2 },
  circle: { width: 34, height: 34, borderRadius: 17, alignItems: 'center', justifyContent: 'center' },
});
