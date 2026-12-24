import { expect, test, type Page } from '@playwright/test';

const origin = 'http://localhost:4173';

async function signedIn(page: Page) {
	await page.route('**/api/auth/me', (route) => route.fulfill({
		json: { id: 'ada', userName: 'ada', displayName: 'Ada Admin', email: null, mustChangePassword: false, roles: ['SuperAdmin'] }
	}));
	await page.route('**/api/projects/overview', (route) => route.fulfill({
		json: {
			projectCount: 0, endpointCount: 0, runsLast7Days: 0, runsPrevious7Days: 0, averageScore: null, previousAverageScore: null,
			scoredRunsLast30Days: 0, failedFindingCount: 0, scoreTrend: [], findings: [], recentRuns: [], recentProjects: []
		}
	}));
}

test('sign-out that never reaches the server stays put and says so', async ({ page }) => {
	await signedIn(page);
	await page.route('**/api/auth/logout', (route) => route.abort());
	await page.goto(`${origin}/`);
	await page.getByRole('button', { name: 'Sign out' }).click();
	await expect(page.getByRole('alert')).toHaveText('Could not sign out. Check your connection and try again.');
	await expect(page).toHaveURL(`${origin}/`);
});

test('sign-out that the server never answers says so after the timeout', async ({ page }) => {
	await signedIn(page);
	await page.route('**/api/auth/logout', () => {});
	await page.goto(`${origin}/`);
	await page.getByRole('button', { name: 'Sign out' }).click();
	await expect(page.getByRole('alert')).toHaveText('Could not sign out. Check your connection and try again.', { timeout: 15_000 });
	await expect(page).toHaveURL(`${origin}/`);
});

// The session may still be valid after any of these, so none of them may lead to the sign-in page.
for (const [status, message] of [
	[500, 'Could not sign out. The server hit an error (HTTP 500). Try again or check its logs.'],
	[503, 'Could not sign out. Check your connection and try again.']
] as const) {
	test(`sign-out answered ${status} stays put and says so`, async ({ page }) => {
		await signedIn(page);
		await page.route('**/api/auth/logout', (route) => route.fulfill({ status }));
		await page.goto(`${origin}/`);
		await page.getByRole('button', { name: 'Sign out' }).click();
		await expect(page.getByRole('alert')).toHaveText(message);
		await expect(page).toHaveURL(`${origin}/`);
	});
}

for (const status of [204, 401]) {
	test(`sign-out answered ${status} goes to the sign-in page`, async ({ page }) => {
		await signedIn(page);
		await page.route('**/api/auth/logout', (route) => route.fulfill({ status }));
		await page.goto(`${origin}/`);
		await page.getByRole('button', { name: 'Sign out' }).click();
		await expect(page).toHaveURL(`${origin}/login`);
	});
}
