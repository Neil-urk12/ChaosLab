import type { Overview as OverviewData, ProjectListRow } from '@web/api';

import { useLoad } from '@/lib/api';
import { useSettings } from '@/lib/settings';
import { Overview } from '@/pulse/overview';
import { Projects } from '@/verdict/projects';

// The first screen: the overview in Pulse, the projects in Verdict, which has no overview.
export default function Home() {
  return useSettings().design === 'verdict' ? <VerdictHome /> : <PulseHome />;
}

const PulseHome = () => <Overview {...useLoad<OverviewData>('/api/projects/overview')} />;
const VerdictHome = () => <Projects {...useLoad<ProjectListRow[]>('/api/projects')} />;
