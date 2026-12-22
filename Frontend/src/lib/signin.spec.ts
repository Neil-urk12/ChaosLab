import { describe, expect, it } from 'vitest';
import { signInFailureMessage } from './signin';

const unreachable = 'Sign-in failed. Check that the server is running and try again.';

describe('signInFailureMessage', () => {
	it.each([500, 501, 505, 510, 512, 519, 531, 599])('reports a %i as an error the server answered with', (status) => {
		expect(signInFailureMessage(status)).toBe(`The server hit an error (HTTP ${status}). Try again or check its logs.`);
	});

	it.each([502, 503, 504, 511, 520, 521, 522, 524, 530])('keeps the connection message for a %i from a proxy or captive Wi-Fi page', (status) => {
		expect(signInFailureMessage(status)).toBe(unreachable);
	});

	it('keeps the connection message when no response came', () => {
		expect(signInFailureMessage()).toBe(unreachable);
	});
});
