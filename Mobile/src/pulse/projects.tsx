import { useRouter } from 'expo-router';

import type { ProjectListRow } from '@web/api';
import { score } from '@web/format';

import type { Load } from '@/lib/api';
import { scoreText, scoreTone } from '@/lib/describe';

import { Block, EmptyState, Item, Page } from './ui';

export function Projects({ data, load }: { data?: ProjectListRow[]; load: Load }) {
  const router = useRouter();
  return (
    <Page tab title="Projects" load={load}>
      {data?.length === 0 ? <EmptyState title="No projects yet" text="Projects you are a member of appear here." /> : null}
      <Block gap={0}>
        {data?.map((project, index) => (
          <Item
            key={project.id}
            tone={scoreTone(project.latestScore)}
            title={project.name}
            note={project.description}
            sub={[project.baseUrl, scoreText(project)].filter(Boolean).join('\n')}
            value={score(project.latestScore)}
            last={index === data.length - 1}
            onPress={() => router.push(`/projects/${project.id}`)}
          />
        ))}
      </Block>
    </Page>
  );
}
