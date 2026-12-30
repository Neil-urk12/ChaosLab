// Statuses that mean the server never answered: 502, 503 and 504 from a reverse proxy and 520 to 530 from Cloudflare
// when the backend behind it is down, unreachable or timed out, and 511 from a captive Wi-Fi login page.
function isProxyStatus(status: number) {
	return (status >= 502 && status <= 504) || status === 511 || (status >= 520 && status <= 530);
}

// Whether ChaosLab itself answered with a server error, rather than a proxy in front of it.
export function isServerError(status: number) {
	return status >= 500 && status < 600 && !isProxyStatus(status);
}

// Message for a failed sign-in. `status` is the HTTP status of the response that failed, or undefined when no response
// came. Only a 5xx that ChaosLab itself sent is reported as a server error; anything else may be a connection problem.
export function signInFailureMessage(status?: number): string {
	if (status !== undefined && isServerError(status))
		return `The server hit an error (HTTP ${status}). Try again or check its logs.`;
	return 'Sign-in failed. Check that the server is running and try again.';
}

// Shown when the sign-in worked but the request after it was not signed in, so the browser dropped the cookie. The cookie
// is Secure: Safari refuses it over plain HTTP even on localhost, and every browser refuses it over plain HTTP elsewhere.
export const COOKIE_DROPPED_MESSAGE =
	'Your browser did not keep the sign-in cookie. Open ChaosLab over HTTPS, or on localhost in Chrome, Edge or Firefox.';
