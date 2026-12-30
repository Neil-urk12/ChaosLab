import { expect, test } from '@playwright/test';

const unreachable = 'Sign-in failed. Check that the server is running and try again.';

// Each case answers POST /api/auth/login with a status, or aborts it, and checks the message the page shows.
const cases = [
	{ name: 'wrong credentials (401)', status: 401, message: 'Invalid username, email, or password.' },
	{ name: 'a server error (500)', status: 500, message: 'The server hit an error (HTTP 500). Try again or check its logs.' },
	{ name: 'a proxy whose backend is down (502)', status: 502, message: unreachable },
	{ name: 'no answer (aborted request)', status: null, message: unreachable }
];

for (const { name, status, message } of cases) {
	test(`sign-in explains ${name}`, async ({ page }) => {
		await page.route('**/api/auth/login', (route) => (status === null ? route.abort() : route.fulfill({ status })));
		await page.goto('http://localhost:4173/login');
		await page.getByLabel('Username or email', { exact: true }).fill('admin');
		await page.getByLabel('Password', { exact: true }).fill('secret');
		await page.getByRole('button', { name: 'Sign in' }).click();
		await expect(page.getByRole('alert')).toHaveText(message);
	});
}

test('sign-in explains a server error while loading the profile (500)', async ({ page }) => {
	await page.route('**/api/auth/login', (route) => route.fulfill({ status: 200 }));
	await page.route('**/api/auth/me', (route) => route.fulfill({ status: 500 }));
	await page.goto('http://localhost:4173/login');
	await page.getByLabel('Username or email', { exact: true }).fill('admin');
	await page.getByLabel('Password', { exact: true }).fill('secret');
	await page.getByRole('button', { name: 'Sign in' }).click();
	await expect(page.getByRole('alert')).toHaveText('The server hit an error (HTTP 500). Try again or check its logs.');
});

// Sign-in works, but the browser drops the Secure cookie (plain HTTP), so the profile request is not signed in.
test('sign-in explains a cookie the browser dropped (profile 401)', async ({ page }) => {
	await page.route('**/api/auth/login', (route) => route.fulfill({ status: 200 }));
	await page.route('**/api/auth/me', (route) => route.fulfill({ status: 401 }));
	await page.goto('http://localhost:4173/login');
	await page.getByLabel('Username or email', { exact: true }).fill('admin');
	await page.getByLabel('Password', { exact: true }).fill('secret');
	await page.getByRole('button', { name: 'Sign in' }).click();
	await expect(page.getByRole('alert')).toHaveText(
		'Your browser did not keep the sign-in cookie. Open ChaosLab over HTTPS, or on localhost in Chrome, Edge or Firefox.'
	);
	await expect(page).toHaveURL('http://localhost:4173/login');
});
