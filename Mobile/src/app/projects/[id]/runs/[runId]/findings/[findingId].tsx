import { useLocalSearchParams } from 'expo-router';

import { orMissing } from '@/lib/results';
import { useRun } from '@/lib/run';
import { useSettings } from '@/lib/settings';
import { Finding as PulseFinding } from '@/pulse/finding';
import { Finding as VerdictFinding } from '@/verdict/finding';

export default function FindingScreen() {
  const { id, runId, findingId } = useLocalSearchParams<{ id: string; runId: string; findingId: string }>();
  const results = useRun(id, runId);
  const finding = results.findings.find((row) => row.id === findingId);
  const { design } = useSettings();
  const props = { ...results, finding, load: orMissing(results.load, finding, 'This finding is not part of the run.') };
  return design === 'verdict' ? <VerdictFinding {...props} /> : <PulseFinding {...props} />;
}
