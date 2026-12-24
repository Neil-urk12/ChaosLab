import { expect, test, type Page } from '@playwright/test';

const origin = 'http://localhost:4173';
const rerunId = '00000000-0000-4000-8000-000000000007';

const scenario = (id: string, endpointId: string, httpMethod: string, path: string, type: string, enabled = true) => ({
	id, endpointId, httpMethod, path, operationId: null, type, parameters: {}, reason: '', enabled, invariants: []
});

const scenarios = [
	scenario('s1', 'e1', 'GET', '/payments', 'Latency'),
	scenario('s2', 'e1', 'GET', '/payments', 'SlowDrip', false),
	scenario('s3', 'e2', 'POST', '/payments', 'Latency'),
	scenario('s4', 'e2', 'POST', '/payments', 'DuplicateRequest')
];

const preflight = (blockers: string[] = []) => ({
	target: { name: 'Staging', baseUrl: 'https://api.test', kind: 'Staging', authorized: true },
	reachability: blockers.length ? { reachable: false, status: null, error: 'No response within 30 s.', elapsedMs: 30000 } : { reachable: true, status: 200, error: null, elapsedMs: 42 },
	credentials: [],
	spec: { openApiVersion: '3.0.3', operationCount: 3, neverTestCount: 1 },
	scoringVersion: '1.0',
	blockers,
	skips: [{ scenarioId: 's4', reason: 'No credential is stored for this operation, so there is none to take away.' }],
	unfillable: [{ endpointId: 'e2', reason: 'The request body is required, but it has no saved test value.' }]
});

async function mockApi(page: Page, blockers: string[] = []) {
	const posted: unknown[] = [];
	await page.route('**/api/auth/me', (route) => route.fulfill({
		json: { id: 'me', userName: 'me', displayName: 'Maya', email: null, mustChangePassword: false, roles: [] }
	}));
	await page.route('**/api/projects/overview', (route) => route.fulfill({
		json: {
			projectCount: 1, endpointCount: 0, runsLast7Days: 0, runsPrevious7Days: 0, averageScore: null, previousAverageScore: null,
			scoredRunsLast30Days: 0, failedFindingCount: 0, scoreTrend: [], findings: [], recentRuns: [], recentProjects: []
		}
	}));
	await page.route(/\/api\/projects\/p(\/|$)/, (route) => {
		const path = new URL(route.request().url()).pathname;
		if (path === '/api/projects/p')
			return route.fulfill({
				json: {
					id: 'p', name: 'Payments', description: null, defaultEnvironment: { name: 'Staging', baseUrl: 'https://api.test' },
					endpointCount: 2, scenarioCount: 4, completedRunCount: 0, failedFindingCount: 0, latest: null, spec: null,
					members: [{ userId: 'me', displayName: 'Maya', role: 'Owner' }], findings: [], recentRuns: []
				}
			});
		if (path === '/api/projects/p/scenarios') return route.fulfill({ json: { endpointCount: 2, scenarios } });
		if (path === '/api/projects/p/findings') {
			const run = { id: rerunId, number: 7, status: 'Completed', completedAt: '2026-11-28T00:00:00Z' };
			const finding = (outcome: string, scenarioId: string) => ({ id: scenarioId, outcome, scenarioId });
			return route.fulfill({ json: { runs: [run], run, findings: [finding('Degraded', 's2'), finding('Failed', 'gone'), finding('Passed', 's1')] } });
		}
		if (path === '/api/projects/p/runs/preflight') return route.fulfill({ json: preflight(blockers) });
		if (path === '/api/projects/p/runs' && route.request().method() === 'POST') {
			posted.push(route.request().postDataJSON());
			return route.fulfill({ status: 201, json: { id: 'r1' } });
		}
		return route.fulfill({ status: 404, json: null });
	});
	return posted;
}

test('starts a run with the chosen scenarios after confirming state-changing ones', async ({ page }) => {
	const posted = await mockApi(page);
	await page.goto(`${origin}/projects/p/runs/new`);
	await expect(page.getByText('Target reachable')).toBeVisible();
	await expect(page.getByText('"Never test" operation is hidden')).toBeVisible();
	// s4 is selected and the preflight says it will be skipped, so the run would get no score.
	await expect(page.getByRole('status').filter({ hasText: 'will be skipped' })).toContainText(
		'1 scenario: No credential is stored for this operation'
	);
	// e2's request can't be built: s3 fails, and s4 is skipped before that, so it isn't counted again.
	const unfillable = page.getByRole('status').filter({ hasText: "can't build the request" });
	await expect(unfillable).toContainText('POST /payments (1 scenario): The request body is required');

	const start = page.getByRole('button', { name: 'Start run' });
	await expect(start).toBeDisabled();
	// No reset request in this target: the confirmation says what that risks.
	await expect(page.getByText(/No reset request is set/)).toBeVisible();
	await page.getByRole('checkbox', { name: /I understand/ }).check();
	await expect(start).toBeEnabled();

	// Deselecting GET /payments leaves only the POST scenarios.
	await page.getByRole('listitem').filter({ hasText: 'GET' }).filter({ hasText: '/payments' }).first().getByRole('checkbox').uncheck();
	await page.getByLabel('Scenarios at once').selectOption('3');
	await page.getByLabel('Retry runner errors').selectOption('1');
	await start.click();

	await expect(page).toHaveURL(`${origin}/projects/p/runs/r1`);
	expect(posted).toEqual([
		{ scenarioIds: ['s3', 's4'], baselineRequests: true, concurrency: 3, runnerRetries: 1, confirmStateChanging: true }
	]);
});

test('a preflight blocker keeps the run from starting', async ({ page }) => {
	await mockApi(page, ['The target is unreachable: No response within 30 s.']);
	await page.goto(`${origin}/projects/p/runs/new`);
	await expect(page.getByRole('alert')).toContainText('The target is unreachable');
	await page.getByRole('checkbox', { name: /I understand/ }).check();
	await expect(page.getByRole('button', { name: 'Start run' })).toBeDisabled();
});

test('rerun starts from the failed or degraded scenarios still in the catalog', async ({ page }) => {
	const posted = await mockApi(page);
	await page.goto(`${origin}/projects/p/runs/new?rerun=${rerunId}`);
	await expect(page.getByRole('status').filter({ hasText: 'Rerunning' })).toHaveText(
		/Rerunning the 2 failed or degraded scenarios of RUN-007\.\s+1 is no longer in the included endpoints/
	);
	await expect(page.getByText('Target reachable')).toBeVisible();
	// Only the degraded GET scenario is selected, so no state-changing confirmation is needed and neither warning shows.
	await expect(page.getByText("won't be scored")).toHaveCount(0);
	await page.getByRole('button', { name: 'Start run' }).click();
	await expect(page).toHaveURL(`${origin}/projects/p/runs/r1`);
	expect(posted).toEqual([{ scenarioIds: ['s2'], baselineRequests: true, concurrency: 1, runnerRetries: 0, confirmStateChanging: false }]);
});

test('state-changing confirmation text is readable in light mode', async ({ page }) => {
	await page.emulateMedia({ colorScheme: 'light' });
	await mockApi(page);
	await page.goto(`${origin}/projects/p/runs/new`);

	const confirmation = page.locator('label', { hasText: /I understand/ });
	await expect(confirmation).toBeVisible();
	const luminance = await confirmation.evaluate((el) => {
		const ctx = document.createElement('canvas').getContext('2d')!;
		ctx.fillStyle = getComputedStyle(el).color;
		ctx.fillRect(0, 0, 1, 1);
		const [r, g, b] = ctx.getImageData(0, 0, 1, 1).data;
		const linear = [r, g, b].map((v) => {
			const c = v / 255;
			return c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4;
		});
		return 0.2126 * linear[0] + 0.7152 * linear[1] + 0.0722 * linear[2];
	});
	expect(luminance).toBeLessThan(0.15);
});
