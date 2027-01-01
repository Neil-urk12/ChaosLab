import type { RunDetail, RunFindings } from '@web/api';
import { SEVERITIES } from '@web/findings';

import { useLoad, type Load } from './api';
import { worstFirst } from './results';

// The findings query answers 404 for a run that has no findings yet.
const NO_FINDINGS: RunFindings = { runs: [], run: null, findings: [] };

export const isActive = (run: Pick<RunDetail, 'status'>) => run.status === 'Queued' || run.status === 'Running';

// One run and its findings. The run screen and both detail screens read the same two cached requests.
export function useRun(id: string, runId: string) {
  const run = useLoad<RunDetail>(`/api/projects/${id}/runs/${runId}`);
  const loaded = useLoad<RunFindings>(`/api/projects/${id}/findings?run=${runId}`, NO_FINDINGS);
  const findings = [...(loaded.data?.findings ?? [])].sort(worstFirst(SEVERITIES));
  const load: Load = {
    loading: run.load.loading || loaded.load.loading,
    error: run.load.error ?? loaded.load.error,
    refreshing: run.load.refreshing || loaded.load.refreshing,
    onRefresh: () => {
      run.load.onRefresh();
      loaded.load.onRefresh();
    },
  };
  return {
    run: run.data,
    findings,
    // What needs work: the failed and degraded findings, worst first.
    problems: findings.filter((finding) => finding.outcome === 'Failed' || finding.outcome === 'Degraded'),
    // In run order: every scenario that started or was skipped while the run is active (its feed is newest first), and
    // the full list once it is finished.
    scenarios: run.data?.scenarios ?? [...(run.data?.live?.feed ?? [])].reverse(),
    // The run's own address, which its scenario and finding screens extend.
    here: `/projects/${id}/runs/${runId}` as const,
    load,
  };
}

export type RunResults = ReturnType<typeof useRun>;

// The stored requests of a scenario; only those that failed or were degraded have any.
export const eventsOf = (run: RunDetail | undefined, executionId: string | null | undefined) =>
  run?.timelines.find((row) => row.executionId === executionId)?.events ?? [];
