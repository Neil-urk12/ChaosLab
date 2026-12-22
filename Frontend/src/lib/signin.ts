// Statuses a proxy answers with when the backend behind it is down, so they mean the server never answered: 502, 503
// and 504 from a reverse proxy, and 520 to 530 from Cloudflare (origin down, unreachable or timed out).
function isProxyStatus(status: number) {
	return (status >= 502 && status <= 504) || (status >= 520 && status <= 530);
}

// Message for a failed sign-in. `status` is the HTTP status of the response that failed, or undefined when no response
// came. Only a 5xx that ChaosLab itself sent is reported as a server error; anything else may be a connection problem.
export function signInFailureMessage(status?: number): string {
	if (status !== undefined && status >= 500 && status < 600 && !isProxyStatus(status))
		return `The server hit an error (HTTP ${status}). Try again or check its logs.`;
	return 'Sign-in failed. Check that the server is running and try again.';
}
