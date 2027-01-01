import { useRouter } from 'expo-router';
import { StyleSheet, View } from 'react-native';

import type { ProjectDetail } from '@web/api';
import { scoreChange } from '@web/compare';
import { relative, score, scoreLabel } from '@web/format';

import type { Load } from '@/lib/api';
import { areasOf, environmentText, runRowText, scoreTone, specText } from '@/lib/describe';
import { changeText, midSentence } from '@/lib/results';
import { projectSentence, splitAreas, strongSentence, unjudgedSentence } from '@/lib/verdict';

import { LinkRow, Page, Say, Section, Square, Txt, useVerdict } from './ui';

export function Project({ project, load }: { project?: ProjectDetail; load: Load }) {
  const theme = useVerdict();
  const router = useRouter();
  const latest = project?.latest;
  const tone = scoreTone(latest?.score);
  const areas = areasOf(latest?.breakdown);
  const { weak, strong, unjudged } = splitAreas(areas);

  return (
    <Page
      tone={tone}
      nav={project?.name ?? 'Project'}
      load={load}
      head={
        latest ? (
          <>
            <Txt size={112} line={112} weight={800} on={tone} maxFontSizeMultiplier={1.3} style={styles.score}>
              {score(latest.score)}
            </Txt>
            <Say on={tone} size={27}>
              {projectSentence(scoreLabel(latest.score), areas)}
            </Say>
            <Txt size={15} weight={500} on={tone}>
              {[changeText(scoreChange(latest.previousScore, latest.score), 'the previous run'), `Scored ${midSentence(relative(latest.completedAt))}`]
                .filter(Boolean)
                .join('. ')}
            </Txt>
          </>
        ) : (
          <>
            <Say on="none">{project?.recentRuns.length ? 'No score yet.' : 'No runs yet.'}</Say>
            <Txt size={18} line={26} on="none">
              {project?.recentRuns.length ? 'A run is scored when every scenario in it ran.' : 'Start a run from the web app. The score and any findings show up here.'}
            </Txt>
          </>
        )
      }>
      {project ? (
        <>
          {weak.length ? (
            <Section title="Needs work">
              {weak.map((area) => (
                <View key={area.label} accessible style={[styles.area, { borderColor: theme.line }]}>
                  <Txt line={22} style={styles.grow}>
                    {area.label}
                  </Txt>
                  <Square value={area.score} size={40} />
                </View>
              ))}
            </Section>
          ) : null}
          {strong.length ? (
            <Section title="Holds up">
              <Txt>{strongSentence(strong)}</Txt>
            </Section>
          ) : null}
          {unjudged.length ? (
            <Section title="Not scored">
              <Txt>{unjudgedSentence(unjudged)}</Txt>
            </Section>
          ) : null}
          {project.recentRuns.length ? (
            <Section title="Runs">
              {project.recentRuns.map((run) => (
                <LinkRow
                  key={run.id}
                  left={<Square value={run.score} />}
                  title={relative(run.createdAt)}
                  sub={runRowText(run)}
                  onPress={() => router.push(`/projects/${project.id}/runs/${run.id}`)}
                />
              ))}
            </Section>
          ) : null}
          <Section title="The API">
            {project.description ? <Txt>{project.description}</Txt> : null}
            <Txt size={15} line={22} color="dim">
              {`${environmentText(project)}. ${specText(project)}`}
            </Txt>
          </Section>
        </>
      ) : null}
    </Page>
  );
}

const styles = StyleSheet.create({
  score: { letterSpacing: -5 },
  area: { flexDirection: 'row', alignItems: 'center', gap: 12, minHeight: 56, paddingVertical: 6, borderBottomWidth: 1 },
  grow: { flex: 1 },
});
