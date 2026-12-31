import type { Overview as OverviewData } from '@web/api';

import { useLoad } from '@/lib/api';
import { Overview } from '@/pulse/overview';

export default function Home() {
  return <Overview {...useLoad<OverviewData>('/api/projects/overview')} />;
}
