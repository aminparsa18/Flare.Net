import type { PageLoad } from './$types';
import { redirect } from '@sveltejs/kit';
import { withBase } from '#lib/paths.ts';

// Moved under Settings > Workspace; keeps old bookmarks and deep links (incl. ?query) working.
export const load: PageLoad = ({ url }) => {
	redirect(307, withBase('/settings/audit-log') + url.search);
};
