import { expect, test, type Page } from '@playwright/test';

const origin = 'http://localhost:4173';

const endpoint = (id: string, httpMethod: string, path: string) => ({
	id, httpMethod, path, operationId: null, tag: null, security: [], requestBody: null, responses: ['200'], scenarioCount: 0,
	testing: 'Included', change: null, inputs: [], body: null, saved: null, missing: []
});

// Signed in as Maya, owner of project "a", whose spec has 11 GETs (two pages) and two writes.
async function mockSpec(page: Page, patchStatus = 204) {
	const patched: unknown[] = [];
	await page.route('**/api/auth/me', (route) => route.fulfill({
		json: { id: 'maya', userName: 'maya', displayName: 'Maya Chen', email: null, mustChangePassword: false, roles: [] }
	}));
	await page.route('**/api/projects/overview', (route) => route.fulfill({
		json: {
			projectCount: 1, endpointCount: 13, runsLast7Days: 0, runsPrevious7Days: 0, averageScore: null, previousAverageScore: null,
			scoredRunsLast30Days: 0, failedFindingCount: 0, scoreTrend: [], findings: [], recentRuns: [], recentProjects: []
		}
	}));
	await page.route(/\/api\/projects\/a$/, (route) => route.fulfill({
		json: {
			id: 'a', name: 'Payment Gateway', description: null, defaultEnvironment: null, endpointCount: 13, scenarioCount: 0,
			completedRunCount: 0, failedFindingCount: 0, latest: null, spec: null,
			members: [{ userId: 'maya', displayName: 'Maya Chen', role: 'Owner' }], findings: [], recentRuns: []
		}
	}));
	await page.route(/\/api\/projects\/a\/spec$/, (route) => route.fulfill({
		json: {
			id: 's', title: 'Payments', openApiVersion: '3.0.3', filename: 'payments.yaml', sourceType: 'FileUpload', sourceUrl: null,
			importedAt: '2026-11-30T08:00:00Z', importedBy: 'Maya Chen', securitySchemes: [], changes: null, schemas: null,
			endpoints: [
				...Array.from({ length: 11 }, (_, i) => endpoint(`g${i}`, 'GET', `/reports/${i}`)),
				endpoint('p', 'POST', '/payments'),
				endpoint('d', 'DELETE', '/payments/{id}')
			]
		}
	}));
	await page.route(/\/api\/projects\/a\/spec\/endpoints$/, (route) => {
		patched.push(route.request().postDataJSON());
		return route.fulfill(patchStatus === 204 ? { status: 204 } : { status: patchStatus, json: {} });
	});
	return patched;
}

test('owner marks every write operation Never test in one action', async ({ page }) => {
	const patched = await mockSpec(page);
	await page.goto(`${origin}/projects/a/spec`);
	await expect(page.getByText('Set all 13 matching endpoints to')).toBeVisible();

	const methods = page.getByRole('group', { name: 'Filter by method' });
	await methods.getByRole('button', { name: 'POST' }).click();
	await methods.getByRole('button', { name: 'DELETE' }).click();
	await page.getByLabel('Set the 2 matching endpoints to').selectOption('NeverTest');
	await page.getByRole('button', { name: 'Apply' }).click();

	await expect.poll(() => patched).toEqual([{ endpointIds: ['p', 'd'], testing: 'NeverTest' }]);
	await expect(page.getByLabel('Testing for POST /payments')).toHaveValue('NeverTest');
	await expect(page.getByLabel('Testing for DELETE /payments/{id}')).toHaveValue('NeverTest');
});

test('a refused bulk change puts the choices back', async ({ page }) => {
	await mockSpec(page, 403);
	await page.goto(`${origin}/projects/a/spec`);

	await page.getByRole('group', { name: 'Filter by method' }).getByRole('button', { name: 'POST' }).click();
	await page.getByRole('button', { name: 'Apply' }).click();

	await expect(page.getByRole('alert')).toHaveText("You don't have permission to do this.");
	await expect(page.getByLabel('Testing for POST /payments')).toHaveValue('Included');
});

test('rows stay locked during a bulk change, and a replaced spec asks for a reload', async ({ page }) => {
	await mockSpec(page);
	let release!: () => void;
	const held = new Promise<void>((resolve) => (release = resolve));
	// Added after mockSpec, so this route wins.
	await page.route(/\/api\/projects\/a\/spec\/endpoints$/, async (route) => {
		await held;
		await route.fulfill({ status: 409, json: "Some endpoints aren't in the current specification. Reload to see it." });
	});
	await page.goto(`${origin}/projects/a/spec`);

	await page.getByRole('group', { name: 'Filter by method' }).getByRole('button', { name: 'POST' }).click();
	await page.getByRole('button', { name: 'Apply' }).click();
	const row = page.getByLabel('Testing for POST /payments');
	await expect(row).toBeDisabled();

	release();
	await expect(page.getByRole('alert')).toHaveText("Some endpoints aren't in the current specification. Reload to see it.");
	await expect(row).toBeEnabled();
	await expect(row).toHaveValue('Included');
});

test('Apply waits for a row save in flight', async ({ page }) => {
	await mockSpec(page);
	let release!: () => void;
	const held = new Promise<void>((resolve) => (release = resolve));
	await page.route(/\/api\/projects\/a\/spec\/endpoints\/p$/, async (route) => {
		await held;
		await route.fulfill({ status: 204 });
	});
	await page.goto(`${origin}/projects/a/spec`);

	await page.getByRole('group', { name: 'Filter by method' }).getByRole('button', { name: 'POST' }).click();
	await page.getByLabel('Testing for POST /payments').selectOption('Excluded');
	const apply = page.getByRole('button', { name: 'Apply' });
	await expect(apply).toBeDisabled();

	release();
	await expect(apply).toBeEnabled();
});

test('a row from a replaced spec asks for a reload', async ({ page }) => {
	await mockSpec(page);
	await page.route(/\/api\/projects\/a\/spec\/endpoints\/p$/, (route) => route.fulfill({ status: 409, json: '' }));
	await page.goto(`${origin}/projects/a/spec`);

	await page.getByRole('group', { name: 'Filter by method' }).getByRole('button', { name: 'POST' }).click();
	await page.getByLabel('Testing for POST /payments').selectOption('Excluded');

	await expect(page.getByRole('alert')).toHaveText("This endpoint isn't in the current specification. Reload to see it.");
	await expect(page.getByLabel('Testing for POST /payments')).toHaveValue('Included');
});

test('a form body is entered as fields, and an unsendable body is marked', async ({ page }) => {
	await mockSpec(page);
	await page.route(/\/api\/projects\/a\/spec$/, (route) => route.fulfill({
		json: {
			id: 's', title: 'Payments', openApiVersion: '3.0.3', filename: 'payments.yaml', sourceType: 'FileUpload', sourceUrl: null,
			importedAt: '2026-11-30T08:00:00Z', importedBy: 'Maya Chen', securitySchemes: [], changes: null, schemas: null,
			endpoints: [
				{
					...endpoint('login', 'POST', '/login'), missing: ['request body'],
					body: {
						contentType: 'application/x-www-form-urlencoded', required: true, hasExample: false,
						schema: { type: 'object', required: ['username'], properties: { username: { type: 'string' } } }
					}
				},
				{ ...endpoint('upload', 'POST', '/upload'), missing: ['request body (unsupported type)'] }
			]
		}
	}));
	const saved: unknown[] = [];
	await page.route(/\/spec\/endpoints\/login\/test-values$/, (route) => {
		saved.push(route.request().postDataJSON());
		return route.fulfill({ status: 204 });
	});
	await page.goto(`${origin}/projects/a/spec`);
	await expect(page.getByRole('row', { name: /\/upload/ })).toContainText("Can't run: ChaosLab sends JSON and form bodies");

	await page.getByRole('row', { name: /\/login/ }).getByRole('button', { name: 'Add' }).click();
	await expect(page.getByText('ChaosLab sends them as a form')).toBeVisible();
	await page.getByRole('button', { name: 'Draft from schema' }).click();
	await page.getByRole('button', { name: 'Save test values' }).click();
	await expect.poll(() => saved).toEqual([{ parameters: {}, body: { username: 'string' } }]);
});

test('an optional query parameter is offered, marked as optional, and saved', async ({ page }) => {
	await mockSpec(page);
	await page.route(/\/api\/projects\/a\/spec$/, (route) => route.fulfill({
		json: {
			id: 's', title: 'Pets', openApiVersion: '3.0.3', filename: 'pets.yaml', sourceType: 'FileUpload', sourceUrl: null,
			importedAt: '2026-11-30T08:00:00Z', importedBy: 'Maya Chen', securitySchemes: [], changes: null, schemas: null,
			endpoints: [
				{
					...endpoint('pets', 'GET', '/pets'),
					inputs: [
						{ key: 'query:limit', in: 'query', name: 'limit', example: '10', generated: false, required: true },
						{ key: 'query:status', in: 'query', name: 'status', example: 'available', generated: false, required: false }
					]
				}
			]
		}
	}));
	const saved: unknown[] = [];
	await page.route(/\/spec\/endpoints\/pets\/test-values$/, (route) => {
		saved.push(route.request().postDataJSON());
		return route.fulfill({ status: 204 });
	});
	await page.goto(`${origin}/projects/a/spec`);
	await expect(page.getByText("Can't run yet")).toHaveCount(0);

	await page.getByRole('row', { name: /\/pets/ }).getByRole('button', { name: 'Add' }).click();
	await expect(page.getByLabel('limit (query)')).toHaveAttribute('placeholder', 'Spec example: 10');
	const status = page.getByLabel('status (query, optional)');
	await expect(status).toHaveAttribute('placeholder', 'Empty: not sent. Spec example: available');
	await status.fill('sold');
	await page.getByRole('button', { name: 'Save test values' }).click();
	await expect.poll(() => saved).toEqual([{ parameters: { 'query:status': 'sold' }, body: null }]);
});

test('saved values a re-import left without a parameter or body are dropped on the next save', async ({ page }) => {
	await mockSpec(page);
	await page.route(/\/api\/projects\/a\/spec$/, (route) => route.fulfill({
		json: {
			id: 's', title: 'Pets', openApiVersion: '3.0.3', filename: 'pets.yaml', sourceType: 'FileUpload', sourceUrl: null,
			importedAt: '2026-11-30T08:00:00Z', importedBy: 'Maya Chen', securitySchemes: [], changes: null, schemas: null,
			endpoints: [
				{
					...endpoint('pets', 'POST', '/pets'),
					inputs: [
						{ key: 'query:limit', in: 'query', name: 'limit', example: null, generated: false, required: true },
						{ key: 'query:state', in: 'query', name: 'state', example: null, generated: false, required: false }
					],
					// The spec had query:status and a body before the re-import.
					saved: { parameters: { 'query:limit': '10', 'query:status': 'sold' }, body: { name: 'Rex' } }
				}
			]
		}
	}));
	const saved: unknown[] = [];
	await page.route(/\/spec\/endpoints\/pets\/test-values$/, (route) => {
		saved.push(route.request().postDataJSON());
		return route.fulfill({ status: 204 });
	});
	await page.goto(`${origin}/projects/a/spec`);

	await page.getByRole('row', { name: /\/pets/ }).getByRole('button', { name: 'Edit · saved' }).click();
	await expect(page.getByLabel('limit (query)')).toHaveValue('10');
	await page.getByLabel('state (query, optional)').fill('open');
	await page.getByRole('button', { name: 'Save test values' }).click();
	await expect.poll(() => saved).toEqual([{ parameters: { 'query:limit': '10', 'query:state': 'open' }, body: null }]);
});
