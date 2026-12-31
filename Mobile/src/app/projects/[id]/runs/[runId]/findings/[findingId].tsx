import { useLocalSearchParams } from 'expo-router';

import { orMissing } from '@/lib/results';
import { useRun } from '@/lib/run';
import { Finding } from '@/pulse/finding';

export default function FindingScreen() {
  const { id, runId, findingId } = useLocalSearchParams<{ id: string; runId: string; findingId: string }>();
  const results = useRun(id, runId);
  const finding = results.findings.find((row) => row.id === findingId);
  return <Finding {...results} finding={finding} load={orMissing(results.load, finding, 'This finding is not part of the run.')} />;
}
