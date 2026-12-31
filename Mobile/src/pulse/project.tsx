import { useRouter } from 'expo-router';
import { StyleSheet, View } from 'react-native';

import type { ProjectDetail } from '@web/api';
import { scoreChange } from '@web/compare';
import { relative, score, scoreLabel } from '@web/format';

import type { Load } from '@/lib/api';
import { areasOf, environmentText, runRowText, scoreTone, specText } from '@/lib/describe';
import { changeText, midSentence } from '@/lib/results';
import { splitAreas, type Area } from '@/lib/verdict';

import { ScoreLine } from './drawings';
import { BigScore, Block, EmptyState, Heading, Item, Page, Txt, toneColor, usePulse } from './ui';

export function Project({ project, load }: { project?: ProjectDetail; load: Load }) {
  const router = useRouter();
  const latest = project?.latest;
  const runs = project?.recentRuns ?? [];
  const scored = runs.filter((run) => run.score != null).reverse();
  const when = (run: (typeof runs)[number]) => relative(run.completedAt ?? run.createdAt);
  // Weakest first; an area that was not judged comes last.
  const areas = areasOf(latest?.breakdown).sort((a, b) => (a.score ?? 101) - (b.score ?? 101));

  return (
    <Page title={project?.name ?? 'Project'} sub={project ? environmentText(project) : undefined} load={load}>
      {project ? (
        <>
          {project.description ? (
            <Block>
              <Txt color="dim">{project.description}</Txt>
            </Block>
          ) : null}

          {latest ? (
            <>
              <Block>
                <BigScore
                  value={score(latest.score)}
                  label={scoreLabel(latest.score)}
                  tone={scoreTone(latest.score)}
                  note={[changeText(scoreChange(latest.previousScore, latest.score), 'the previous run'), `Scored ${midSentence(relative(latest.completedAt))}`]
                    .filter(Boolean)
                    .join('. ')}
                />
              </Block>
              {scored.length ? <ScoreLine scores={scored.map((run) => run.score!)} from={when(scored[0])} to={when(scored.at(-1)!)} /> : null}
              {areas.length ? (
                <Block gap={14}>
                  <Heading right="Out of 100">{splitAreas(areas).weak.length ? 'Where it is weak' : 'Score by area'}</Heading>
                  {areas.map((area) => (
                    <AreaBar key={area.label} area={area} />
                  ))}
                </Block>
              ) : null}
            </>
          ) : runs.length ? (
            <EmptyState title="No score yet" text="A run is scored when every scenario in it ran." />
          ) : (
            <EmptyState title="No runs yet" text="Start a run from the web app. The score, its trend and any findings show up here." />
          )}

          {runs.length ? (
            <Block gap={2}>
              <Heading>Recent runs</Heading>
              {runs.map((run, index) => (
                <Item
                  key={run.id}
                  tone={scoreTone(run.score)}
                  title={relative(run.createdAt)}
                  sub={runRowText(run)}
                  value={score(run.score)}
                  last={index === runs.length - 1}
                  onPress={() => router.push(`/projects/${project.id}/runs/${run.id}`)}
                />
              ))}
            </Block>
          ) : null}

          <Block>
            <Heading>API</Heading>
            <Txt size={14} line={21} color="dim">
              {specText(project)}
            </Txt>
          </Block>
        </>
      ) : null}
    </Page>
  );
}

function AreaBar({ area: { label, score: value } }: { area: Area }) {
  const theme = usePulse();
  const tone = scoreTone(value);
  return (
    <View accessible style={styles.area}>
      <View style={styles.row}>
        <Txt size={14} line={20} style={styles.label}>
          {label}
        </Txt>
        <Txt size={14} line={20} weight={600} color={tone}>
          {value == null ? 'Not judged' : score(value)}
        </Txt>
      </View>
      <View style={[styles.bar, { backgroundColor: theme.line }]}>
        {value == null ? null : <View style={[styles.bar, { width: `${Math.max(value, 2)}%`, backgroundColor: toneColor(theme, tone) }]} />}
      </View>
    </View>
  );
}

const styles = StyleSheet.create({
  area: { gap: 6 },
  row: { flexDirection: 'row', justifyContent: 'space-between', gap: 12 },
  label: { flexShrink: 1 },
  bar: { height: 6, borderRadius: 3 },
});
