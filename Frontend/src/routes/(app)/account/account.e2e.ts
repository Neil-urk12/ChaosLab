import { expect, test, type Page } from '@playwright/test';

const origin = 'http://localhost:4173';

// Signed in as the SuperAdmin; `answer` is what POST /api/auth/change-password returns.
async function mockAccount(page: Page, answer: { status: number; json?: unknown }) {
	const sent: unknown[] = [];
	await page.route('**/api/auth/me', (route) => route.fulfill({
		json: { id: 'ada', userName: 'ada', displayName: 'Ada Admin', email: null, mustChangePassword: false, roles: ['SuperAdmin'] }
	}));
	await page.route('**/api/projects/overview', (route) => route.fulfill({
		json: {
			projectCount: 0, endpointCount: 0, runsLast7Days: 0, runsPrevious7Days: 0, averageScore: null, previousAverageScore: null,
			scoredRunsLast30Days: 0, failedFindingCount: 0, scoreTrend: [], findings: [], recentRuns: [], recentProjects: []
		}
	}));
	await page.route('**/api/auth/change-password', (route) => {
		sent.push(route.request().postDataJSON());
		return route.fulfill(answer);
	});
	return sent;
}

async function fill(page: Page, current: string, next: string, confirm = next) {
	await page.getByLabel('Current password', { exact: true }).fill(current);
	await page.getByLabel('New password', { exact: true }).fill(next);
	await page.getByLabel('Confirm password', { exact: true }).fill(confirm);
	await page.getByRole('button', { name: 'Change password' }).click();
}

test('a signed-in user opens Account from the sidebar and changes their password', async ({ page }) => {
	const sent = await mockAccount(page, { status: 204 });
	await page.goto(`${origin}/`);
	await page.getByRole('complementary').getByRole('link', { name: 'Ada Admin' }).click();
	await expect(page).toHaveURL(`${origin}/account`);
	await expect(page.getByRole('navigation', { name: 'Breadcrumb' })).toHaveText(/Workspace\s*\/\s*Account/);

	await fill(page, 'Old1!password', 'New1!password', 'typo');
	await expect(page.getByRole('alert')).toHaveText("Passwords don't match. Re-enter the new password.");
	expect(sent).toEqual([]);

	await fill(page, 'Old1!password', 'New1!password');
	await expect(page.getByRole('status')).toHaveText('Password changed.');
	await expect(page).toHaveURL(`${origin}/account`);
	await expect(page.getByLabel('Current password', { exact: true })).toHaveValue('');
	expect(sent).toEqual([{ currentPassword: 'Old1!password', newPassword: 'New1!password' }]);
});

test('Account opens from the top bar on a narrow screen, and shows why a change was refused', async ({ page }) => {
	await page.setViewportSize({ width: 390, height: 844 });
	await mockAccount(page, { status: 400, json: { errors: { password: ['Incorrect password.'] } } });
	await page.goto(`${origin}/`);
	await page.getByRole('link', { name: 'Account' }).click();

	await fill(page, 'wrong', 'New1!password');
	await expect(page.getByRole('alert')).toHaveText('Incorrect password.');
	await expect(page.getByRole('status')).toBeHidden();
	await expect(page.getByLabel('Current password', { exact: true })).toHaveValue('wrong');
});

test('the required password change still continues to the dashboard', async ({ page }) => {
	const sent = await mockAccount(page, { status: 204 });
	await page.goto(`${origin}/setup`);
	await page.getByLabel('Current password', { exact: true }).fill('Old1!password');
	await page.getByLabel('New password', { exact: true }).fill('New1!password');
	await page.getByLabel('Confirm password', { exact: true }).fill('New1!password');
	await page.getByRole('button', { name: 'Save password & continue' }).click();
	await expect(page).toHaveURL(`${origin}/`);
	expect(sent).toHaveLength(1);
});
