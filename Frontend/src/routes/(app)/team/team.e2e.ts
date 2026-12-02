import { expect, test, type Page } from '@playwright/test';

const origin = 'http://localhost:4173';

const user = (id: string, firstName: string, lastName: string, extra: Record<string, boolean> = {}) => ({
	id, userName: id, firstName, lastName, displayName: `${firstName} ${lastName}`, email: `${id}@chaoslab.test`,
	isSuperAdmin: false, disabled: false, mustChangePassword: false, createdAt: '2026-09-12T08:00:00Z', ...extra
});

// Signed in as the SuperAdmin, with one active and one disabled account.
async function mockAccounts(page: Page) {
	const sent: { method: string; url: string; body: unknown }[] = [];
	await page.route('**/api/auth/me', (route) => route.fulfill({
		json: { id: 'admin', userName: 'admin', displayName: 'Ada Admin', email: null, mustChangePassword: false, roles: ['SuperAdmin'] }
	}));
	await page.route('**/api/projects/overview', (route) => route.fulfill({
		json: {
			projectCount: 0, endpointCount: 0, runsLast7Days: 0, runsPrevious7Days: 0, averageScore: null, previousAverageScore: null,
			scoredRunsLast30Days: 0, failedFindingCount: 0, scoreTrend: [], findings: [], recentRuns: [], recentProjects: []
		}
	}));
	await page.route(/\/api\/users$/, (route) => route.fulfill({
		json: [user('admin', 'Ada', 'Admin', { isSuperAdmin: true }), user('lee', 'Lee', 'Park', { disabled: true }), user('priya', 'Priya', 'Nair')]
	}));
	await page.route(/\/api\/users\/.+/, (route) => {
		const request = route.request();
		sent.push({ method: request.method(), url: new URL(request.url()).pathname, body: request.postDataJSON() });
		return route.fulfill({ status: 204 });
	});
	return sent;
}

test('SuperAdmin edits, resets, disables, enables and deletes accounts', async ({ page }) => {
	const sent = await mockAccounts(page);
	await page.goto(`${origin}/team`);
	await expect(page.getByText('3 accounts')).toBeVisible();
	await expect(page.getByRole('row', { name: /Lee Park/ }).getByText('Disabled')).toBeVisible();

	// The SuperAdmin's own row only offers editing.
	await page.getByRole('button', { name: 'Actions for Ada Admin' }).click();
	await expect(page.getByRole('menuitem')).toHaveText(['Edit details…']);

	await page.getByRole('button', { name: 'Actions for Priya Nair' }).click();
	await page.getByRole('menuitem', { name: 'Edit details…' }).click();
	const edit = page.getByRole('complementary', { name: 'Edit account' });
	await edit.getByLabel('Last name').fill('Nair-Shah');
	await edit.getByRole('button', { name: 'Save changes' }).click();
	await expect(edit).toBeHidden();

	await page.getByRole('button', { name: 'Actions for Priya Nair' }).click();
	await page.getByRole('menuitem', { name: 'Reset password…' }).click();
	await page.getByRole('complementary', { name: 'Reset password' }).getByLabel('New temporary password').fill('Tt3#temporary');
	await page.getByRole('button', { name: 'Reset password', exact: true }).click();

	await page.getByRole('button', { name: 'Actions for Priya Nair' }).click();
	await page.getByRole('menuitem', { name: 'Disable account' }).click();
	await page.getByRole('dialog', { name: 'Disable Priya Nair?' }).getByRole('button', { name: 'Disable account' }).click();
	await page.getByRole('button', { name: 'Actions for Lee Park' }).click();
	await page.getByRole('menuitem', { name: 'Enable account' }).click();
	await page.getByRole('button', { name: 'Actions for Lee Park' }).click();
	await page.getByRole('menuitem', { name: 'Delete account' }).click();
	await page.getByRole('dialog', { name: 'Delete Lee Park?' }).getByRole('button', { name: 'Delete account' }).click();

	await expect.poll(() => sent.length).toBe(5);
	expect(sent).toEqual([
		{ method: 'PATCH', url: '/api/users/priya', body: { firstName: 'Priya', lastName: 'Nair-Shah', email: 'priya@chaoslab.test' } },
		{ method: 'POST', url: '/api/users/priya/password', body: { password: 'Tt3#temporary' } },
		{ method: 'PUT', url: '/api/users/priya/disabled', body: { disabled: true } },
		{ method: 'PUT', url: '/api/users/lee/disabled', body: { disabled: false } },
		{ method: 'DELETE', url: '/api/users/lee', body: null }
	]);
});

test('New account opens the form in a dialog, which closes once the account is created', async ({ page }) => {
	await mockAccounts(page);
	await page.goto(`${origin}/team`);
	await expect(page.getByLabel('Username')).toBeHidden();

	await page.getByRole('button', { name: 'New account' }).click();
	const dialog = page.getByRole('dialog', { name: 'New account' });
	await dialog.getByLabel('First name').fill('Sam');
	await dialog.getByLabel('Last name').fill('Lee');
	await dialog.getByLabel('Username').fill('sam');
	await dialog.getByLabel('Email').fill('sam@chaoslab.test');
	await dialog.getByLabel('Temporary password').fill('Tt3#temporary');
	await dialog.getByRole('button', { name: 'Create account' }).click();

	await expect(dialog).toBeHidden();
	await expect(page.getByRole('status')).toHaveText(/Created sam\./);

	// The next account action replaces the message.
	await page.getByRole('button', { name: 'Actions for Lee Park' }).click();
	await page.getByRole('menuitem', { name: 'Enable account' }).click();
	await expect(page.getByRole('status')).toBeHidden();
});

test('a refused new account reopens the dialog with its error if it was closed mid-request', async ({ page }) => {
	await mockAccounts(page);
	// Created before the route, so respond() works even if the handler has not run yet.
	let respond!: () => void;
	const gate = new Promise<void>((resolve) => (respond = resolve));
	await page.route(/\/api\/users$/, async (route) => {
		if (route.request().method() !== 'POST') return route.fallback();
		await gate;
		return route.fulfill({ status: 400, json: { errors: { username: ['Username sam is already taken.'] } } });
	});
	await page.goto(`${origin}/team`);
	await page.getByRole('button', { name: 'New account' }).click();
	const dialog = page.getByRole('dialog', { name: 'New account' });
	await dialog.getByLabel('First name').fill('Sam');
	await dialog.getByLabel('Last name').fill('Lee');
	await dialog.getByLabel('Username').fill('sam');
	await dialog.getByLabel('Email').fill('sam@chaoslab.test');
	await dialog.getByLabel('Temporary password').fill('Tt3#temporary');
	await dialog.getByRole('button', { name: 'Create account' }).click();
	await expect(dialog.getByRole('button', { name: 'Creating account…' })).toBeVisible();

	await page.keyboard.press('Escape');
	await expect(dialog).toBeHidden();
	// No second form while the first request is in flight, so its result can't land on new input.
	await expect(page.getByRole('button', { name: 'New account' })).toBeDisabled();
	respond();

	await expect(dialog.getByRole('alert')).toHaveText('Username sam is already taken.');
	await expect(dialog.getByLabel('Username')).toHaveValue('sam');
});

test('a server refusal is shown above the list', async ({ page }) => {
	await mockAccounts(page);
	await page.route(/\/api\/users\/lee$/, (route) => route.fulfill({ status: 409, json: 'Lee Park is the only owner of Payments. Make someone else an owner first.' }));
	await page.goto(`${origin}/team`);
	await page.getByRole('button', { name: 'Actions for Lee Park' }).click();
	await page.getByRole('menuitem', { name: 'Delete account' }).click();
	await page.getByRole('dialog').getByRole('button', { name: 'Delete account' }).click();
	await expect(page.getByRole('alert')).toHaveText(/only owner of Payments/);
});

test('a rejected password stays in the open panel with its error', async ({ page }) => {
	await mockAccounts(page);
	await page.route(/\/api\/users\/priya\/password$/, (route) => route.fulfill({
		status: 400, json: { errors: { password: ['Passwords must have at least one digit.'] } }
	}));
	await page.goto(`${origin}/team`);
	await page.getByRole('button', { name: 'Actions for Priya Nair' }).click();
	await page.getByRole('menuitem', { name: 'Reset password…' }).click();
	const reset = page.getByRole('complementary', { name: 'Reset password' });
	await reset.getByLabel('New temporary password').fill('weak');
	await reset.getByRole('button', { name: 'Reset password' }).click();
	await expect(reset.getByRole('alert')).toHaveText('Passwords must have at least one digit.');
});
