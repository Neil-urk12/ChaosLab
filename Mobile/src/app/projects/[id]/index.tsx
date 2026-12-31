import { useLocalSearchParams } from 'expo-router';

import type { ProjectDetail } from '@web/api';

import { useLoad } from '@/lib/api';
import { Project } from '@/pulse/project';

export default function ProjectScreen() {
  const { id } = useLocalSearchParams<{ id: string }>();
  const { data, load } = useLoad<ProjectDetail>(`/api/projects/${id}`);
  return <Project project={data} load={load} />;
}
