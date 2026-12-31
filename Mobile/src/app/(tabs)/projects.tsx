import { Redirect } from 'expo-router';

import type { ProjectListRow } from '@web/api';

import { useLoad } from '@/lib/api';
import { useSettings } from '@/lib/settings';
import { Projects } from '@/pulse/projects';

// Verdict lists the projects on its first screen. A redirect only acts once this tab is in front.
export default function ProjectsScreen() {
  return useSettings().design === 'verdict' ? <Redirect href="/" /> : <PulseProjects />;
}

const PulseProjects = () => <Projects {...useLoad<ProjectListRow[]>('/api/projects')} />;
