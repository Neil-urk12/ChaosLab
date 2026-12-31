import { useLocalSearchParams } from 'expo-router';

import { useRun } from '@/lib/run';
import { useSettings } from '@/lib/settings';
import { Run as PulseRun } from '@/pulse/run';
import { Run as VerdictRun } from '@/verdict/run';

export default function RunScreen() {
  const { id, runId } = useLocalSearchParams<{ id: string; runId: string }>();
  const { design } = useSettings();
  const results = useRun(id, runId);
  return design === 'verdict' ? <VerdictRun {...results} /> : <PulseRun {...results} />;
}
