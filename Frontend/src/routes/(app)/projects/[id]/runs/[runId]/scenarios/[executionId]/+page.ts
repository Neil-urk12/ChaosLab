import { error } from '@sveltejs/kit';
import type { RunFinding, ScenarioDetail } from '$lib/api';

export async function load({ fetch, params }) {
	const base = `/api/projects/${encodeURIComponent(params.id)}`;
	const runId = encodeURIComponent(params.runId);
	const [scenarioRes, findingsRes] = await Promise.all([
		fetch(`${base}/runs/${runId}/scenarios/${encodeURIComponent(params.executionId)}`),
		fetch(`${base}/findings?run=${runId}`)
	]);
	if (scenarioRes.status === 400 || scenarioRes.status === 404) error(404, 'Scenario not found.');
	if (!scenarioRes.ok) error(scenarioRes.status, 'Could not load this scenario.');
	// The findings query answers 404 for a run with no findings yet.
	if (!findingsRes.ok && findingsRes.status !== 404) error(findingsRes.status, 'Could not load findings.');
	const scenario: ScenarioDetail = await scenarioRes.json();
	const all: RunFinding[] = findingsRes.ok ? (await findingsRes.json()).findings : [];
	return { scenario, findings: all.filter((f) => f.executionId === params.executionId) };
}
