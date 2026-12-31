import { useRouter } from 'expo-router';
import { View } from 'react-native';

import type { Overview as OverviewData } from '@web/api';
import { dateTime, relative, score, scoreLabel } from '@web/format';

import { pulse } from '@/constants/theme';
import type { Load } from '@/lib/api';
import { endpointOf, runRowText, scoreText, scoreTone } from '@/lib/describe';
import { midSentence, plural } from '@/lib/results';
import { Logo } from '@/lib/screen';

import { ScoreLine } from './drawings';
import { BigScore, Block, EmptyState, Heading, Item, LinkRow, Page, Txt } from './ui';

export function Overview({ data, load }: { data?: OverviewData; load: Load }) {
  const router = useRouter();
  const trend = data?.scoreTrend ?? [];
  return (
    <Page tab title="Overview" right={<Logo size={36} color={pulse.dark.accent} />} load={load}>
      {!data ? null : data.projectCount === 0 ? (
        <EmptyState title="No projects yet" text="Projects you are a member of appear here." />
      ) : (
        <>
          {data.averageScore == null ? (
            <EmptyState title="No score yet" text="No run was scored in the last 30 days. A run is scored when every scenario in it ran." />
          ) : (
            <>
              <Block>
                <BigScore
                  value={score(data.averageScore)}
                  label={scoreLabel(data.averageScore)}
                  tone={scoreTone(data.averageScore)}
                  note={`Average of ${plural(data.scoredRunsLast30Days, 'scored run')}, last 30 days`}
                />
              </Block>
              {trend.length ? (
                <ScoreLine scores={trend.map((point) => point.score)} from={dateTime(trend[0].completedAt).split(' · ')[0]} to={relative(trend.at(-1)!.completedAt)} />
              ) : null}
            </>
          )}

          <Block gap={2}>
            <Heading right={`${data.failedFindingCount} failed`}>Needs attention</Heading>
            {data.findings.length === 0 ? (
              <Txt size={14} color="dim">
                {"No failed findings in the projects' latest scored runs."}
              </Txt>
            ) : null}
            {/* These rows do not say which run they come from, so they open the project. */}
            {data.findings.map((finding, index) => (
              <Item
                key={finding.id}
                tone="bad"
                title={finding.summary}
                sub={`${endpointOf(finding)} in ${finding.projectName}`}
                last={index === data.findings.length - 1}
                onPress={() => router.push(`/projects/${finding.projectId}`)}
              />
            ))}
          </Block>

          {data.recentRuns.length ? (
            <Block gap={2}>
              <Heading>Recent runs</Heading>
              {data.recentRuns.map((run, index) => (
                <Item
                  key={run.id}
                  tone={scoreTone(run.score)}
                  title={`${run.projectName}, ${midSentence(relative(run.createdAt))}`}
                  sub={runRowText(run)}
                  value={score(run.score)}
                  last={index === data.recentRuns.length - 1}
                  onPress={() => router.push(`/projects/${run.projectId}/runs/${run.id}`)}
                />
              ))}
            </Block>
          ) : null}

          <Block gap={2}>
            <Heading right={data.projectCount}>Projects</Heading>
            <View>
              {data.recentProjects.map((project) => (
                <Item
                  key={project.id}
                  tone={scoreTone(project.latestScore)}
                  title={project.name}
                  sub={scoreText(project)}
                  value={score(project.latestScore)}
                  onPress={() => router.push(`/projects/${project.id}`)}
                />
              ))}
            </View>
            <LinkRow label="All projects" onPress={() => router.navigate('/projects')} />
          </Block>
        </>
      )}
    </Page>
  );
}
