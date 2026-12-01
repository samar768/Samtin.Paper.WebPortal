export const salesInvoicePath = '/dashboard/sale-invoice';

/** Invoice types entered through the Sales Invoice form (General drafts use the preview form). */
export const entryProfiles = ['other', 'reel', 'sheet'] as const;
export type EntryProfile = (typeof entryProfiles)[number];
const isDraftProfile = (profile: string): profile is EntryProfile => (entryProfiles as readonly string[]).includes(profile);

export function salesInvoiceHref(profile: string, editor?: { id: string } | { draft: string }) {
	const query = new URLSearchParams();
	if (profile) query.set('profile', profile);
	if (editor) {
		if ('id' in editor) query.set('invoice', editor.id);
		else query.set('draft', editor.draft);
	}
	return query.size ? `${salesInvoicePath}?${query}` : salesInvoicePath;
}

export function salesInvoiceView(pathname: string, params: Pick<URLSearchParams, 'get'>) {
	if (pathname !== salesInvoicePath) return { kind: 'outside' } as const;
	const profile = params.get('profile') ?? '';
	const id = params.get('invoice');
	const draft = params.get('draft');
	const listHref = salesInvoiceHref(profile);
	if (id && !draft) return { kind: 'record', profile, id, key: JSON.stringify([profile, id]), listHref } as const;
	if (draft && !id && (!profile || profile === 'general' || isDraftProfile(profile)) && /^[a-f0-9-]{36}$/i.test(draft)) {
		const draftProfile: EntryProfile | 'general' = isDraftProfile(profile) ? profile : 'general';
		return { kind: 'draft', profile, draftProfile, draft, key: `draft:${draftProfile}:${draft}`, listHref } as const;
	}
	return { kind: id !== null || draft !== null ? 'invalid' : 'list', profile, listHref } as const;
}
