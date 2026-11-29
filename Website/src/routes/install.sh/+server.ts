import { installScript } from '$lib/site';

export const prerender = true;

export const GET = () => new Response(installScript, { headers: { 'content-type': 'text/plain; charset=utf-8' } });
