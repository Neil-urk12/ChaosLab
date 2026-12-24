import { expect, test, type Page } from '@playwright/test';

const origin = 'http://localhost:4173';

async function mockOverview(page: Page, role: 'Owner' | 'Viewer', latestRunId: string | null) {
	await page.route('**/api/auth/me', (route) => route.fulfill({
		json: { id: 'maya', userName: 'maya', displayName: 'Maya Chen', email: null, mustChangePassword: false, roles: [] }
	}));
	await page.route('**/api/projects/overview', (route) => route.fulfill({
		json: {
			projectCount: 1, endpointCount: 0, runsLast7Days: 0, runsPrevious7Days: 0, averageScore: null, previousAverageScore: null,
			scoredRunsLast30Days: 0, failedFindingCount: 0, scoreTrend: [], findings: [], recentRuns: [], recentProjects: []
		}
	}));
	await page.route(/\/api\/projects\/a$/, (route) => route.fulfill({
		json: {
			id: 'a', name: 'Payment Gateway', description: null, defaultEnvironment: null, endpointCount: 4, scenarioCount: 12,
			completedRunCount: latestRunId ? 1 : 0, failedFindingCount: 0,
			latest: latestRunId ? { runId: latestRunId, completedAt: '2026-12-01T10:00:00Z', score: 85, previousScore: null, breakdown: null } : null,
			spec: null,
			members: [{ userId: 'maya', displayName: 'Maya Chen', role }],
			findings: [],
			recentRuns: []
		}
	}));
}

test('project overview panel actions link to their pages for an owner', async ({ page }) => {
	await mockOverview(page, 'Owner', 'run-9');
	await page.goto(`${origin}/projects/a`);

	await expect(page.getByRole('link', { name: 'View full report' })).toHaveAttribute('href', '/projects/a/runs/run-9');
	await expect(page.getByRole('link', { name: 'View all', exact: true })).toHaveAttribute('href', '/projects/a/findings');
	await expect(page.getByRole('link', { name: 'View all runs' })).toHaveAttribute('href', '/projects/a/runs');
	await expect(page.getByRole('link', { name: 'Manage team' })).toHaveAttribute('href', '/projects/a/team');
});

test('non-owners see View team and View full report stays hidden before any scored run', async ({ page }) => {
	await mockOverview(page, 'Viewer', null);
	await page.goto(`${origin}/projects/a`);

	await expect(page.getByRole('link', { name: 'View team' })).toHaveAttribute('href', '/projects/a/team');
	await expect(page.getByRole('link', { name: 'View all runs' })).toHaveAttribute('href', '/projects/a/runs');
	await expect(page.getByRole('link', { name: 'View all', exact: true })).toHaveAttribute('href', '/projects/a/findings');
	await expect(page.getByText('View full report')).toHaveCount(0);
});

test('a category score is coloured by the rounded score that is shown', async ({ page }) => {
	await mockOverview(page, 'Owner', 'run-9');
	await page.route(/\/api\/projects\/a$/, async (route) => route.fulfill({
		json: {
			id: 'a', name: 'Payment Gateway', description: null, defaultEnvironment: null, endpointCount: 4, scenarioCount: 12,
			completedRunCount: 1, failedFindingCount: 0,
			latest: {
				runId: 'run-9', completedAt: '2026-12-01T10:00:00Z', score: 85, previousScore: null,
				breakdown: [{ category: 'Retry', score: 69.6 }, { category: 'Timeout', score: 69.4 }]
			},
			spec: null, members: [{ userId: 'maya', displayName: 'Maya Chen', role: 'Owner' }], findings: [], recentRuns: []
		}
	}));
	await page.goto(`${origin}/projects/a`);

	const breakdown = page.getByRole('definition');
	await expect(breakdown.filter({ hasText: /^70$/ })).not.toHaveClass(/text-amber-300/);
	await expect(breakdown.filter({ hasText: /^69$/ })).toHaveClass(/text-amber-300/);
});
