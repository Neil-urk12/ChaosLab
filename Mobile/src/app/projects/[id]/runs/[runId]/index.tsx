import { useLocalSearchParams } from 'expo-router';

import { useRun } from '@/lib/run';
import { Run } from '@/pulse/run';

export default function RunScreen() {
  const { id, runId } = useLocalSearchParams<{ id: string; runId: string }>();
  return <Run {...useRun(id, runId)} />;
}
