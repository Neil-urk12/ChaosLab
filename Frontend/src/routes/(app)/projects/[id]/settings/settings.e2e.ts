import { expect, test, type Page } from '@playwright/test';

const origin = 'http://localhost:4173';

const oldToken = 'a'.repeat(64);
const newToken = 'b'.repeat(64);

async function mockSettings(page: Page) {
	let token = oldToken;
	const headers: { id: string; name: string; value: string | null; secret: boolean; hint: string | null; appliesTo: string[] }[] = [];
	const schemes: unknown[] = [];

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
			id: 'a', name: 'Payment Gateway', description: null, defaultEnvironment: null, endpointCount: 0, scenarioCount: 0,
			completedRunCount: 0, failedFindingCount: 0, latest: null, spec: null,
			members: [{ userId: 'maya', displayName: 'Maya Chen', role: 'Owner' }], findings: [], recentRuns: []
		}
	}));
	await page.route(/\/api\/projects\/a\/environment$/, (route) => route.fulfill({
		json: {
			target: {
				id: 'env-1',
				name: 'Test',
				baseUrl: 'https://api.example.test/v1',
				kind: 'Test',
				requestTimeoutSeconds: 30,
				verifyTls: true,
				authorizedBy: 'Maya Chen',
				authorizedAt: '2026-11-30T08:00:00Z',
				dependencyUrl: 'https://payments.example.test',
				simulatorToken: token,
				resetRequest: 'POST /test/reset'
			},
			specServers: [],
			schemes,
			headers
		}
	}));
	await page.route(/\/api\/projects\/a\/environment\/headers$/, (route) => {
		const body = route.request().postDataJSON();
		headers.push({ id: 'h-1', name: body.name, value: body.value, secret: false, hint: null, appliesTo: body.appliesTo });
		return route.fulfill({ status: 204 });
	});

	return {
		headers,
		schemes,
		setToken: (next: string) => {
			token = next;
		}
	};
}

test('an account without access is added to a stored credential and then shown by its hint only', async ({ page }) => {
	const state = await mockSettings(page);
	const credential = {
		authType: 'Bearer', label: null, hint: '3f9a', username: null, validatedAt: null, valid: null, validation: null,
		expiredHint: null as string | null, forbiddenHint: null as string | null, forbiddenUsername: null
	};
	state.schemes.push({
		name: 'bearerAuth', inSpec: true, type: 'http', httpScheme: 'bearer', in: null, parameterName: null,
		operations: ['GET /payments'], credential
	});
	let sent: unknown = null;
	await page.route(/\/api\/projects\/a\/environment\/credentials\/bearerAuth\/forbidden$/, (route) => {
		sent = route.request().postDataJSON();
		credential.forbiddenHint = '41b7';
		return route.fulfill({ status: 204 });
	});

	await page.goto(`${origin}/projects/a/settings`);
	const expired = page.locator('#credentials div.space-y-2', { hasText: 'Expired token' }).last();
	await expect(expired).toContainText("ChaosLab can't make an expired one. Without it, an invalid one stands in.");
	const forbidden = page.locator('#credentials div.space-y-2', { hasText: 'Account without access' }).last();
	await forbidden.getByRole('button', { name: '+ Add' }).click();
	await forbidden.getByLabel('Secret', { exact: true }).fill('viewer-token-41b7');
	await forbidden.getByRole('button', { name: 'Save' }).click();

	await expect(forbidden).toContainText('41b7');
	await expect(forbidden).not.toContainText('viewer-token');
	expect(sent).toEqual({ secret: 'viewer-token-41b7', username: null });
	await expect(forbidden.getByRole('button', { name: 'Remove' })).toBeVisible();
});

test('replacing a Basic account without access starts from its saved username', async ({ page }) => {
	const state = await mockSettings(page);
	state.schemes.push({
		name: 'basicAuth', inSpec: true, type: 'http', httpScheme: 'basic', in: null, parameterName: null, operations: ['GET /payments'],
		credential: {
			authType: 'Basic', label: null, hint: '3f9a', username: 'ci', validatedAt: null, valid: null, validation: null,
			expiredHint: null, forbiddenHint: '0000', forbiddenUsername: 'viewer'
		}
	});

	await page.goto(`${origin}/projects/a/settings`);
	// Basic has no expired form.
	await expect(page.locator('#credentials')).not.toContainText('Expired');
	const forbidden = page.locator('#credentials div.space-y-2', { hasText: 'Account without access' }).last();
	await expect(forbidden).toContainText('viewer');
	await forbidden.getByRole('button', { name: 'Replace' }).click();
	await expect(forbidden.getByLabel('Username')).toHaveValue('viewer');
	await expect(forbidden.getByLabel('Password', { exact: true })).toHaveValue('');
});

test('replacing the simulator token and adding a header preserve unsaved target edits', async ({ page }) => {
	const state = await mockSettings(page);
	await page.route(/\/api\/projects\/a\/environment\/simulator-token$/, (route) => {
		state.setToken(newToken);
		return route.fulfill({ status: 204 });
	});

	await page.goto(`${origin}/projects/a/settings`);

	const replaceRow = page.getByRole('button', { name: 'Replace token' }).locator('..');
	await expect(replaceRow).toContainText('Use this if the address leaked. Your API must then be pointed at the new address.');
	await expect(page.locator('code')).toHaveText(`/api/simulator/${oldToken}`);
	await expect(page.locator('#target')).toContainText('Required before saving a target. Confirmed by Maya Chen');

	// Edit every target field without saving, including re-confirming authorization after changing Base URL.
	await page.getByLabel('Base URL').fill('https://staging-api.example.test/v2');
	await page.getByLabel('Environment label').selectOption('Staging');
	await page.getByLabel('Request timeout budget (s)').fill('45');
	await page.getByRole('switch', { name: 'Verify TLS certificates' }).click();
	await page.getByLabel('Dependency URL (optional)').fill('https://payments-v2.example.test');
	await page.getByLabel('Reset request (optional)').fill('POST /test/seed');
	const authorizedBox = page.getByLabel(/I own this API or have explicit authorization to test it/);
	await expect(authorizedBox).not.toBeChecked();
	await authorizedBox.check();

	await page.getByRole('button', { name: 'Replace token' }).click();
	await page.getByRole('dialog').getByRole('button', { name: 'Replace token' }).click();

	await expect(replaceRow.getByRole('status')).toHaveText("Token replaced. Update your API's setting to the new address.");
	await expect(page.locator('code')).toHaveText(`/api/simulator/${newToken}`);

	// Unsaved target edits survive invalidateAll() from replaceToken.
	await expect(page.getByLabel('Base URL')).toHaveValue('https://staging-api.example.test/v2');
	await expect(page.getByLabel('Environment label')).toHaveValue('Staging');
	await expect(page.getByLabel('Request timeout budget (s)')).toHaveValue('45');
	await expect(page.getByRole('switch', { name: 'Verify TLS certificates' })).toHaveAttribute('aria-checked', 'false');
	await expect(page.getByLabel('Dependency URL (optional)')).toHaveValue('https://payments-v2.example.test');
	await expect(page.getByLabel('Reset request (optional)')).toHaveValue('POST /test/seed');
	await expect(authorizedBox).toBeChecked();

	// Unsaved target edits also survive invalidateAll() from adding a global header.
	await page.getByRole('button', { name: '+ Add header' }).click();
	const headersSection = page.locator('#headers');
	await headersSection.getByLabel('Header').fill('X-Tenant-Id');
	await headersSection.getByLabel('Value', { exact: true }).fill('tenant-42');
	await headersSection.getByRole('button', { name: 'Add header' }).click();
	await expect(headersSection.getByRole('cell', { name: 'X-Tenant-Id', exact: true })).toBeVisible();

	await expect(page.getByLabel('Base URL')).toHaveValue('https://staging-api.example.test/v2');
	await expect(page.getByLabel('Reset request (optional)')).toHaveValue('POST /test/seed');
	await expect(authorizedBox).toBeChecked();
});

test('a failed token replacement shows its error next to Replace token instead of Save target', async ({ page }) => {
	await mockSettings(page);
	await page.route(/\/api\/projects\/a\/environment\/simulator-token$/, (route) =>
		route.fulfill({ status: 409, json: 'No dependency URL is set, so there is no simulator token to replace.' })
	);

	await page.goto(`${origin}/projects/a/settings`);
	await page.getByRole('button', { name: 'Replace token' }).click();
	await page.getByRole('dialog').getByRole('button', { name: 'Replace token' }).click();

	const replaceRow = page.getByRole('button', { name: 'Replace token' }).locator('..');
	const alert = replaceRow.getByRole('alert');
	await expect(alert).toHaveText('No dependency URL is set, so there is no simulator token to replace.');
	await expect(page.locator('#target').getByRole('alert')).toHaveCount(1);
});

test('eye toggle reveals and hides primary, expired, and forbidden credential inputs while typing', async ({ page }) => {
	const state = await mockSettings(page);
	const credential = {
		authType: 'Bearer', label: 'staging-ci-token', hint: 'oken', username: null, validatedAt: null, valid: null, validation: null,
		expiredHint: null as string | null, forbiddenHint: null as string | null, forbiddenUsername: null
	};
	state.schemes.push({
		name: 'HTTPBearer', inSpec: true, type: 'http', httpScheme: 'bearer', in: null, parameterName: null,
		operations: ['GET /payments'], credential
	});
	await page.route(/\/api\/projects\/a\/environment\/credentials\/HTTPBearer$/, (route) => {
		const body = route.request().postDataJSON();
		if (body.secret) credential.hint = body.secret.slice(-4);
		return route.fulfill({ status: 204 });
	});

	await page.goto(`${origin}/projects/a/settings`);
	const credentials = page.locator('#credentials');

	// Saved credential only exposes its 4-character hint; clicking Replace shows the masked input with an eye toggle.
	await credentials.getByRole('button', { name: 'Replace' }).click();
	const primaryInput = credentials.getByLabel('Bearer token', { exact: true });
	const primaryToggle = credentials.getByRole('button', { name: 'Show Bearer token' });
	await expect(primaryInput).toHaveAttribute('type', 'password');
	await primaryInput.fill('tok_live_9876');
	await primaryToggle.click();
	await expect(primaryInput).toHaveAttribute('type', 'text');
	await expect(credentials.getByRole('button', { name: 'Hide Bearer token' })).toHaveAttribute('aria-pressed', 'true');
	await credentials.getByRole('button', { name: 'Hide Bearer token' }).click();
	await expect(primaryInput).toHaveAttribute('type', 'password');

	await credentials.getByRole('button', { name: 'Save credentials' }).click();
	await expect(credentials).toContainText('9876');
	await expect(credentials).not.toContainText('tok_live_9876');

	// Expired token and Account without access extras also have eye toggles while entering secrets.
	for (const sectionTitle of ['Expired token', 'Account without access']) {
		const section = page.locator('#credentials div.space-y-2', { hasText: sectionTitle }).last();
		await section.getByRole('button', { name: '+ Add' }).click();
		const secretInput = section.getByLabel('Secret', { exact: true });
		await expect(secretInput).toHaveAttribute('type', 'password');
		await secretInput.fill('secret-value');
		await section.getByRole('button', { name: `Show ${sectionTitle.toLowerCase()} secret` }).click();
		await expect(secretInput).toHaveAttribute('type', 'text');
		await section.getByRole('button', { name: `Hide ${sectionTitle.toLowerCase()} secret` }).click();
		await expect(secretInput).toHaveAttribute('type', 'password');
		await section.getByRole('button', { name: 'Cancel' }).click();
	}
});

test('removing a global header asks first, and going back keeps it', async ({ page }) => {
	const state = await mockSettings(page);
	state.headers.push({ id: 'h-1', name: 'X-Api-Key', value: null, secret: true, hint: 'f00d', appliesTo: [] });
	const deleted: string[] = [];
	await page.route(/\/api\/projects\/a\/environment\/headers\/h-1$/, (route) => {
		deleted.push(route.request().method());
		state.headers.length = 0;
		return route.fulfill({ status: 204 });
	});

	await page.goto(`${origin}/projects/a/settings`);
	const prompt = page.getByRole('dialog', { name: 'Remove header X-Api-Key?' });
	await page.getByRole('button', { name: 'Remove header X-Api-Key' }).click();
	await expect(prompt).toContainText("Its secret value can't be recovered.");
	await prompt.getByRole('button', { name: 'Go back' }).click();
	await expect(prompt).toBeHidden();
	expect(deleted).toEqual([]);

	await page.getByRole('button', { name: 'Remove header X-Api-Key' }).click();
	await prompt.getByRole('button', { name: 'Remove header' }).click();
	await expect(page.getByText('No global headers.')).toBeVisible();
	expect(deleted).toEqual(['DELETE']);
});

test('removing a stored credential or one of its extras asks first, and going back keeps it', async ({ page }) => {
	const state = await mockSettings(page);
	const credential = {
		authType: 'Bearer', label: null, hint: '3f9a', username: null, validatedAt: null, valid: null, validation: null,
		expiredHint: null, forbiddenHint: '41b7' as string | null, forbiddenUsername: null
	};
	const scheme = {
		name: 'bearerAuth', inSpec: true, type: 'http', httpScheme: 'bearer', in: null, parameterName: null,
		operations: ['GET /payments'], credential: credential as typeof credential | null
	};
	state.schemes.push(scheme);
	const deleted: string[] = [];
	await page.route(/\/api\/projects\/a\/environment\/credentials\/bearerAuth(\/forbidden)?$/, (route) => {
		const forbiddenExtra = route.request().url().endsWith('/forbidden');
		deleted.push(`${route.request().method()} ${forbiddenExtra ? 'forbidden' : 'credential'}`);
		if (forbiddenExtra) credential.forbiddenHint = null;
		else scheme.credential = null;
		return route.fulfill({ status: 204 });
	});

	await page.goto(`${origin}/projects/a/settings`);
	const credentials = page.locator('#credentials');

	// The account without access, an extra of the credential.
	const forbidden = page.locator('#credentials div.space-y-2', { hasText: 'Account without access' }).last();
	const extraPrompt = page.getByRole('dialog', { name: 'Remove the account without access?' });
	await forbidden.getByRole('button', { name: 'Remove' }).click();
	await extraPrompt.getByRole('button', { name: 'Go back' }).click();
	await expect(extraPrompt).toBeHidden();
	await expect(forbidden).toContainText('41b7');
	expect(deleted).toEqual([]);
	await forbidden.getByRole('button', { name: 'Remove' }).click();
	await extraPrompt.getByRole('button', { name: 'Remove' }).click();
	await expect(forbidden.getByRole('button', { name: '+ Add' })).toBeVisible();
	expect(deleted).toEqual(['DELETE forbidden']);

	// The credential itself, now the only Remove left.
	const prompt = page.getByRole('dialog', { name: 'Remove the bearerAuth credential?' });
	await credentials.getByRole('button', { name: 'Remove', exact: true }).click();
	await prompt.getByRole('button', { name: 'Go back' }).click();
	await expect(prompt).toBeHidden();
	await expect(credentials).toContainText('3f9a');
	expect(deleted).toEqual(['DELETE forbidden']);
	await credentials.getByRole('button', { name: 'Remove', exact: true }).click();
	await prompt.getByRole('button', { name: 'Remove credential' }).click();
	await expect(credentials).not.toContainText('3f9a');
	expect(deleted).toEqual(['DELETE forbidden', 'DELETE credential']);
});
