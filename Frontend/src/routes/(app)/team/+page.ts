import { error } from '@sveltejs/kit';
import type { UserRow } from '$lib/api';

// Only the SuperAdmin may list accounts; everyone else sees the page's explanation.
export async function load({ fetch, parent }) {
	const { me } = await parent();
	if (!me.roles.includes('SuperAdmin')) return { users: [] as UserRow[] };
	const res = await fetch('/api/users');
	if (!res.ok) error(res.status, 'Could not load the accounts.');
	const users: UserRow[] = await res.json();
	return { users };
}
