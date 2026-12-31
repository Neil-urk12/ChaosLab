import { useLocalSearchParams } from 'expo-router';

import { orMissing } from '@/lib/results';
import { useRun } from '@/lib/run';
import { Scenario } from '@/pulse/scenario';

export default function ScenarioScreen() {
  const { id, runId, executionId } = useLocalSearchParams<{ id: string; runId: string; executionId: string }>();
  const results = useRun(id, runId);
  const scenario = results.scenarios.find((row) => row.executionId === executionId);
  return (
    <Scenario
      {...results}
      scenario={scenario}
      findings={results.findings.filter((finding) => finding.executionId === executionId)}
      load={orMissing(results.load, scenario, 'This scenario is not part of the run.')}
    />
  );
}
