import { useLocalSearchParams } from 'expo-router';

import type { ProjectDetail } from '@web/api';

import { useLoad } from '@/lib/api';
import { useSettings } from '@/lib/settings';
import { Project as PulseProject } from '@/pulse/project';
import { Project as VerdictProject } from '@/verdict/project';

export default function ProjectScreen() {
  const { id } = useLocalSearchParams<{ id: string }>();
  const { data, load } = useLoad<ProjectDetail>(`/api/projects/${id}`);
  const { design } = useSettings();
  return design === 'verdict' ? <VerdictProject project={data} load={load} /> : <PulseProject project={data} load={load} />;
}
