import type { ProjectListRow } from '@web/api';

import { useLoad } from '@/lib/api';
import { Projects } from '@/pulse/projects';

export default function ProjectsScreen() {
  return <Projects {...useLoad<ProjectListRow[]>('/api/projects')} />;
}
