import { useLocalSearchParams } from 'expo-router';

import { orMissing } from '@/lib/results';
import { useRun } from '@/lib/run';
import { useSettings } from '@/lib/settings';
import { Scenario as PulseScenario } from '@/pulse/scenario';
import { Scenario as VerdictScenario } from '@/verdict/scenario';

export default function ScenarioScreen() {
  const { id, runId, executionId } = useLocalSearchParams<{ id: string; runId: string; executionId: string }>();
  const results = useRun(id, runId);
  const scenario = results.scenarios.find((row) => row.executionId === executionId);
  const { design } = useSettings();
  const props = {
    ...results,
    scenario,
    findings: results.findings.filter((finding) => finding.executionId === executionId),
    load: orMissing(results.load, scenario, 'This scenario is not part of the run.'),
  };
  return design === 'verdict' ? <VerdictScenario {...props} /> : <PulseScenario {...props} />;
}
