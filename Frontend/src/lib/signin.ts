// A reverse proxy answers 502, 503 or 504 when the backend behind it is down, so those mean the server never answered.
const proxyStatuses = new Set([502, 503, 504]);

// Message for a failed sign-in. `status` is the HTTP status of the response that failed, or undefined when no response
// came. Only a 5xx that ChaosLab itself sent is reported as a server error; anything else may be a connection problem.
export function signInFailureMessage(status?: number): string {
	if (status !== undefined && status >= 500 && status < 600 && !proxyStatuses.has(status))
		return `The server hit an error (HTTP ${status}). Try again or check its logs.`;
	return 'Sign-in failed. Check that the server is running and try again.';
}
