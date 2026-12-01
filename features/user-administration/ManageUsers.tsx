'use client';

import Link from 'next/link';
import { ChevronLeft, ChevronRight, KeyRound, Pencil, Plus, Search } from 'lucide-react';
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { z } from 'zod';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { useNavigation } from '@/components/erp-navigation';
import { api, errorMessage } from '@/lib/poc-api';
import { base, grantSchema, json, listingSchema, userPath, userSchema, type Grant, type Listing, type User } from './user-admin-api';
const actions = [['A', 'Add'], ['E', 'Edit'], ['D', 'Delete'], ['P', 'Print']] as const;
const toolbar = 'flex min-h-[60px] flex-wrap items-center gap-2 border-b border-slate-200 bg-white px-3 py-2 shadow-xs md:px-5';
type ProfileAction = 'view' | 'edit' | 'password';

function accountActions(user: User, listing: Listing, permissions: boolean) {
	const writable = !permissions && !user.protected && !user.archived;
	return { edit: writable && listing.canEdit, password: writable && listing.canReset };
}

export function ManageUsers({ permissions = false }: { permissions?: boolean }) {
	const { modules } = useNavigation();
	const sibling = modules.flatMap(module => module.items).find(item => item.implemented &&
		item.href === `/dashboard/manage-users/${permissions ? 'users' : 'permissions'}`);
	const [search, setSearch] = useState('');
	const [query, setQuery] = useState('');
	const [page, setPage] = useState(0);
	const [data, setData] = useState<Listing>();
	const [epoch, reload] = useState(0);
	const [selected, setSelected] = useState<User>();
	const [initialAction, setInitialAction] = useState<ProfileAction>('view');
	const [creating, setCreating] = useState(false);
	const [error, setError] = useState('');
	const [loading, setLoading] = useState(true);
	const [notice, setNotice] = useState('');
	const dirty = useRef(false);
	const saving = useRef(false);
	function mayLeave() {
		return !saving.current && (!dirty.current || window.confirm('Discard your unsaved changes?'));
	}
	useEffect(() => {
		function guard(event: Event) {
			if (!mayLeave()) event.preventDefault();
		}
		function beforeUnload(event: BeforeUnloadEvent) {
			if (dirty.current || saving.current) event.preventDefault();
		}
		window.addEventListener('poc:before-navigation', guard);
		window.addEventListener('beforeunload', beforeUnload);
		return () => {
			window.removeEventListener('poc:before-navigation', guard);
			window.removeEventListener('beforeunload', beforeUnload);
		};
	}, []);
	const setDirty = (value: boolean) => { dirty.current = value; };
	const setSaving = (value: boolean) => { saving.current = value; };
	useEffect(() => {
		const controller = new AbortController();
		const params = new URLSearchParams({ permissions: String(permissions), page: String(page) });
		if (query) params.set('search', query);
		api(`${base}?${params}`, listingSchema, { signal: controller.signal })
			.then(result => { if (!controller.signal.aborted) { setData(result); setError(''); setLoading(false); } })
			.catch((failure: unknown) => { if (!controller.signal.aborted) { setError(errorMessage(failure)); setLoading(false); } });
		return () => controller.abort();
	}, [query, epoch, permissions, page]);
	const close = () => {
		if (mayLeave()) { setDirty(false); setSelected(undefined); setCreating(false); }
	};
	const profileOpen = !!selected || creating;
	return <section className="erp-listing overflow-hidden rounded-md border border-slate-200 bg-white">
		<header className="flex flex-wrap items-center justify-between gap-3 border-b border-slate-200 px-3 py-3 md:px-5">
			<div><p className="text-xs text-slate-500">Utility / Manage User</p>
				<h1 className="text-lg font-semibold">{permissions ? 'User Permission' : 'User Maintenance'}</h1></div>
			{profileOpen ? <Button variant="outline" onClick={close}>Back to users</Button> :
			sibling && <Button asChild variant="outline"><Link href={sibling.href} onClick={event => {
				if (!mayLeave()) event.preventDefault();
			}}>{sibling.label}</Link></Button>}
		</header>
		{notice && <p role="status" className="border-b border-slate-200 px-4 py-2 text-sm text-blue-800">{notice}</p>}
		{profileOpen && data ? <UserProfile key={selected?.username ?? 'new'} user={selected} listing={data}
			initialAction={initialAction} permissions={permissions} permissionAvailable={permissions || !!sibling}
			mayLeave={mayLeave} setDirty={setDirty} setSaving={setSaving}
			saved={user => { setNotice('User saved.'); setCreating(false); setSelected(user); setLoading(true); reload(value => value + 1); }}
			removed={() => { setNotice('User removed. ERP history was retained.'); setSelected(undefined); setLoading(true); reload(value => value + 1); }} /> : <>
			<div className={`${toolbar} sticky top-0 z-10`} role="group" aria-label="User directory actions">
				{!permissions && <button type="button" className="erp-create-link disabled:cursor-not-allowed disabled:opacity-50"
					disabled={loading || Boolean(error) || !data?.canCreate} onClick={() => {
						setNotice(''); setDirty(false); setSelected(undefined); setInitialAction('view'); setCreating(true);
					}}><Plus className="size-4" aria-hidden="true" />Add User</button>}
				<form className="flex min-w-0 grow items-center gap-1.5" onSubmit={event => {
					event.preventDefault(); setLoading(true); setPage(0); setQuery(search.trim()); reload(value => value + 1);
				}}>
					<Input className="h-8 min-w-0 sm:max-w-xs" aria-label="Search ERP users" value={search} maxLength={50}
						placeholder="Search login or description" onChange={event => setSearch(event.target.value)} />
					<Button type="submit" size="icon-sm" variant="outline" aria-label="Search users" title="Search users"><Search /></Button>
				</form>
				<div className="ml-auto flex items-center gap-1.5">
					<Button variant="outline" size="icon-sm" aria-label="Previous page" title="Previous page" disabled={loading || page === 0}
						onClick={() => { setLoading(true); setPage(page - 1); }}><ChevronLeft /></Button>
					<span className="whitespace-nowrap px-1 text-xs text-slate-600">Page {page + 1}</span>
					<Button variant="outline" size="icon-sm" aria-label="Next page" title="Next page" disabled={loading || Boolean(error) || !data?.hasMore}
						onClick={() => { setLoading(true); setPage(page + 1); }}><ChevronRight /></Button>
				</div>
			</div>
			{!loading && !error && data && (permissions ? !data.canEditPermissions : !data.canCreate || !data.canEdit || !data.canReset) &&
				<p className="border-b border-amber-100 bg-amber-50 px-3 py-1.5 text-xs text-amber-800 md:px-5">
					{permissions ? 'Read-only permissions in this context.' :
						`${[!data.canCreate && 'Add User', !data.canEdit && 'Edit', !data.canReset && 'Change Password'].filter(Boolean).join(' / ')} unavailable in this context. Check your menu rights and environment write settings.`}
				</p>}
			{error ? <p role="alert" className="p-4 text-destructive">{error}</p> : loading ?
				<p role="status" className="p-4">Loading users...</p> : data && <UserDirectory listing={data} permissions={permissions}
					open={(user, action = 'view') => { setNotice(''); setInitialAction(action); setSelected(user); }} />}
		</>}
	</section>;
}

type DraftGuard = { mayLeave: () => boolean; setDirty: (value: boolean) => void; setSaving: (value: boolean) => void };

function UserDirectory({ listing, permissions, open }: { listing: Listing; permissions: boolean; open: (user: User, action?: ProfileAction) => void }) {
	const showActions = !permissions && (listing.canEdit || listing.canReset);
	return <>
		<div className="overflow-x-auto">
			<table className="w-full min-w-[36rem] text-left text-xs" aria-label="ERP users">
				<thead className="erp-listing-head"><tr>{['Login', 'Description', 'User code', 'Account', 'Company sites', ...(showActions ? ['Actions'] : [])].map(label =>
					<th key={label} scope="col" className="whitespace-nowrap px-3 py-2">{label}</th>)}</tr></thead>
				<tbody>{listing.users.map(user => {
					const allowed = accountActions(user, listing, permissions);
					return <tr key={user.username} className="erp-listing-row border-t">
					<th scope="row" className="px-3 py-1.5"><button type="button" className="erp-listing-reference font-medium hover:underline"
						onClick={() => open(user)}>{user.username}</button></th>
					<td className="px-3 py-1.5">{user.description || '—'}</td>
					<td className="px-3 py-1.5">{user.code || '—'}</td>
					<td className="px-3 py-1.5"><span className="whitespace-nowrap rounded bg-slate-100 px-2 py-1">{user.archived ? 'Removed' :
						user.administrator ? 'Administrator' : user.protected ? 'Protected' : 'Standard'}</span></td>
					<td className="px-3 py-1.5">{user.sites.join(', ') || '—'}</td>
					{showActions && <td className="px-3 py-1.5"><div className="flex gap-1">
						{allowed.edit && <Button size="sm" variant="ghost" aria-label={`Edit ${user.username}`} onClick={() => open(user, 'edit')}><Pencil />Edit</Button>}
						{allowed.password && <Button size="sm" variant="ghost" aria-label={`Change Password for ${user.username}`}
							onClick={() => open(user, 'password')}><KeyRound />Change Password</Button>}
						{!allowed.edit && !allowed.password && <span className="whitespace-nowrap text-slate-500">Read-only</span>}
					</div></td>}
				</tr>; })}</tbody>
			</table>
		</div>
		{!listing.users.length && <p className="p-5 text-center text-slate-500">No matching users.</p>}
		{listing.users.length > 0 && <p className="border-t border-slate-200 px-3 py-2 text-xs text-slate-600 md:px-5">{listing.users.length} users shown</p>}
	</>;
}

const tabs = ['User Details', 'Roles & Permissions', 'More Information', 'Settings'] as const;
type ProfileTab = typeof tabs[number];

function UserProfile({ user, listing, initialAction, permissions, permissionAvailable, saved, removed, mayLeave, setDirty, setSaving }:
	DraftGuard & { user?: User; listing: Listing; initialAction: ProfileAction; permissions: boolean; permissionAvailable: boolean; saved: (user: User) => void; removed: () => void }) {
	const [tab, setTab] = useState<ProfileTab>(permissions ? 'Roles & Permissions' : initialAction === 'password' ? 'Settings' : 'User Details');
	const [action, setAction] = useState(initialAction);
	const [error, setError] = useState('');
	const [busy, setBusy] = useState(false);
	const allowed = user && accountActions(user, listing, permissions);
	function open(section: ProfileTab, nextAction: ProfileAction = 'view') {
		if (busy || !mayLeave()) return;
		setDirty(false); setTab(section); setAction(nextAction); setError('');
	}
	async function remove() {
		if (!user || busy || !window.confirm(`Remove ${user.username}'s login across all companies? The ERP record and history will be retained.`)) return;
		setBusy(true); setSaving(true); setError('');
		try { await api(userPath(user.username), z.undefined(), json('DELETE', { version: user.version })); setDirty(false); removed(); }
		catch (failure) { setError(errorMessage(failure)); }
		finally { setSaving(false); setBusy(false); }
	}
	return <div>
		<div className={`${toolbar} justify-between`}>
			<div className="flex flex-wrap items-center gap-2.5">
				<h2 className="text-base font-semibold">{user?.username ?? 'New user'}</h2>
				<span className="rounded bg-slate-100 px-2 py-1 text-xs text-slate-600">{!user ? 'Unsaved' : user.archived ? 'Removed' : user.protected ? 'Protected' : 'ERP account'}</span>
			</div>
			{!permissions && user && <div className="flex flex-wrap gap-1.5">
				<Button size="sm" variant="outline" disabled={!allowed?.edit || action === 'edit' || busy}
					onClick={() => open('User Details', 'edit')}><Pencil />Edit</Button>
				<Button size="sm" variant="outline" disabled={!allowed?.password || action === 'password' || busy}
					onClick={() => open('Settings', 'password')}><KeyRound />Change Password</Button>
			</div>}
		</div>
		<nav aria-label="User profile sections" className="flex min-w-0 gap-1.5 overflow-x-auto border-b border-slate-200 px-3 py-2 md:px-5">
			{tabs.map(item => <button key={item} type="button" aria-current={tab === item ? 'page' : undefined} disabled={!user && item !== 'User Details'}
				className={`min-h-9 shrink-0 rounded-md border px-3 py-2 text-xs font-medium whitespace-nowrap focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-blue-500 disabled:opacity-50 ${tab === item ? 'border-blue-200 bg-blue-50 text-blue-700' : 'border-transparent text-slate-600 enabled:hover:bg-slate-50 enabled:hover:text-blue-700'}`}
				onClick={() => { if (item !== tab) open(item); }}>{item}</button>)}
		</nav>
		<div className="px-3 py-5 md:px-5">
			{tab === 'User Details' && (!user || (allowed?.edit && action === 'edit') ?
				<ProfileEditor key={user?.version} user={user} listing={listing} setDirty={setDirty} setSaving={setSaving}
					cancel={user ? () => open('User Details') : undefined}
					saved={result => { setAction('view'); saved(result); }} /> :
				<div className="space-y-3">
					{!permissions && !allowed?.edit && <p className="text-sm text-slate-600">Profile editing is unavailable for this account in the current context.</p>}
					<dl className="grid max-w-3xl gap-4 rounded-md border p-4 text-sm sm:grid-cols-3">
						<div><dt className="font-medium">Login name</dt><dd className="mt-1 text-slate-600">{user.username}</dd></div>
						<div><dt className="font-medium">Description</dt><dd className="mt-1 text-slate-600">{user.description || 'None recorded'}</dd></div>
						<div><dt className="font-medium">Allowed sites in this company</dt><dd className="mt-1 text-slate-600">{user.sites.join(', ') || 'None recorded'}</dd></div>
					</dl>
				</div>)}
			{tab === 'Roles & Permissions' && (user && permissionAvailable ?
				<GrantEditor user={user} canEdit={listing.canEditPermissions} mayLeave={mayLeave} setDirty={setDirty} setSaving={setSaving} /> :
				<p className="text-slate-600">{user ? 'This session does not have the User Permission menu grant.' : 'Create the account before assigning menu permissions.'}</p>)}
			{tab === 'More Information' && <dl className="grid gap-5 sm:grid-cols-2">
				<div><dt className="font-medium">ERP user code</dt><dd className="mt-1 text-slate-600">{user?.code || 'Assigned when saved'}</dd></div>
				<div><dt className="font-medium">Linked ERP users</dt><dd className="mt-1 text-slate-600">{user?.linkedUsers.join(', ') || 'None recorded'}</dd></div>
			</dl>}
			{tab === 'Settings' && (permissions || !user ? <p className="text-slate-600">{user ? 'Open User Master to manage account settings.' :
				'Set the initial password in User Details. Additional settings are available after saving.'}</p> :
				<div className="space-y-5">
					{allowed?.password ? action === 'password' ?
						<ProfileEditor user={user} listing={listing} passwordOnly setDirty={setDirty} setSaving={setSaving}
							saved={saved} cancel={() => open('Settings')} /> :
						<p className="text-sm text-slate-600">Select Change Password to set a replacement password for this account.</p> :
						<p className="text-sm text-slate-600">Change Password is unavailable for this account in the current context.</p>}
					{listing.canDelete && !user.protected && !user.archived && <div className="border-t pt-4">
						<p className="mb-2 text-sm text-slate-600">Remove sign-in access across companies without deleting ERP history.</p>
						<Button variant="destructive" disabled={busy} onClick={() => { if (mayLeave()) void remove(); }}>Remove user</Button>
					</div>}
					{error && <p role="alert" className="text-destructive">{error}</p>}
				</div>)}
		</div>
	</div>;
}

function ProfileEditor({ user, listing, saved, passwordOnly = false, setDirty, setSaving, cancel }: Pick<DraftGuard, 'setDirty' | 'setSaving'> & {
	user?: User; listing: Listing; saved: (user: User) => void; passwordOnly?: boolean; cancel?: () => void;
}) {
	const [description, setDescription] = useState(user?.description ?? '');
	const [sites, setSites] = useState(user?.sites ?? []);
	const [busy, setBusy] = useState(false);
	const resetting = passwordOnly;
	const [notice, setNotice] = useState('');
	const [error, setError] = useState('');
	const readOnly = user ? user.protected || user.archived || !(passwordOnly ? listing.canReset : listing.canEdit) : !listing.canCreate;
	async function submit(event: FormEvent<HTMLFormElement>) {
		event.preventDefault();
		if (busy || readOnly) return;
		const form = event.currentTarget;
		const fields = new FormData(form);
		const password = String(fields.get('password') ?? '');
		if ((!user || resetting) && password !== fields.get('confirm')) { setError('Passwords do not match.'); return; }
		setBusy(true); setSaving(true); setNotice(''); setError('');
		try {
			if (user && resetting) {
				await api(`${userPath(user.username)}/password`, z.undefined(), json('PUT', { password }));
				setDirty(false);
				setNotice('Password changed. Existing portal sessions were revoked.');
			} else {
				const result = await api(user ? userPath(user.username) : base, userSchema, user
					? json('PUT', { description, sites, version: user.version })
					: json('POST', { username: fields.get('login'), description, sites, password }));
				setDirty(false);
				saved(result);
				setNotice('User saved.');
			}
		} catch (failure) { setError(errorMessage(failure)); }
		finally {
			for (const name of ['password', 'confirm']) {
				const field = form.elements.namedItem(name);
				if (field instanceof HTMLInputElement) field.value = '';
			}
			setSaving(false); setBusy(false);
		}
	}
	return <form onSubmit={submit} onChange={() => setDirty(true)} className="max-w-3xl space-y-4">
		<h3 className="font-semibold">{passwordOnly ? 'Change Password' : user ? 'Edit user details' : 'New user details'}</h3>
		<fieldset disabled={busy || readOnly} className="space-y-4">
			{!resetting && <label className="block space-y-1 text-sm">Login name
				{user ? <Input value={user.username} readOnly /> : <Input name="login" required maxLength={10} pattern="[a-zA-Z0-9_.\\-]+" />}
			</label>}
			{!resetting && <>
				<label className="block space-y-1 text-sm">Description<Input value={description} required maxLength={50} onChange={event => setDescription(event.target.value)} /></label>
				<fieldset className="rounded-md border p-3">
					<legend className="px-1 text-sm font-medium">Allowed sites in this company</legend>
					<div className="flex flex-wrap gap-3">{listing.sites.map(site => <label key={site.code} className="flex items-center gap-2 text-sm">
						<input type="checkbox" checked={sites.includes(site.code)} onChange={event => setSites(current =>
							event.target.checked ? [...current, site.code] : current.filter(code => code !== site.code))} />
						{site.name || site.code}
					</label>)}</div>
					<p className="mt-2 text-xs text-muted-foreground">No sites means no access to this company.</p>
				</fieldset>
			</>}
			{(!user || resetting) && <>
				{resetting && <p className="text-sm text-muted-foreground">This administrator action replaces the current password and revokes existing portal sessions. It does not end running Windows ERP sessions.</p>}
				<p className="text-sm text-muted-foreground">Use 12-39 characters, including a letter and number. Windows passwords are case-insensitive.</p>
				<label className="block space-y-1 text-sm">New password<Input name="password" type="password" required minLength={12} maxLength={39} autoComplete="new-password" /></label>
				<label className="block space-y-1 text-sm">Confirm password<Input name="confirm" type="password" required minLength={12} maxLength={39} autoComplete="new-password" /></label>
			</>}
			{!readOnly && <div className="flex flex-wrap gap-2">
				<Button type="submit">{busy ? 'Saving...' : resetting ? 'Save new password' : user ? 'Save profile' : 'Create user'}</Button>
				{cancel && <Button type="button" variant="outline" onClick={cancel}>Cancel</Button>}
			</div>}
		</fieldset>
		{error && <p role="alert" className="text-destructive">{error}</p>}
		{notice && <p role="status">{notice}</p>}
	</form>;
}

function viewState(active: Grant['active']) {
	return active === null ? 'none' : active ? 'active' : 'inactive';
}

function GrantEditor({ user, canEdit, mayLeave, setDirty, setSaving }: DraftGuard & { user: User; canEdit: boolean }) {
	const [grants, setGrants] = useState<Grant[]>();
	const [placement, setPlacement] = useState('');
	const [selected, setSelected] = useState<Grant>();
	const [status, setStatus] = useState<ReturnType<typeof viewState>>('none');
	const [error, setError] = useState('');
	const [notice, setNotice] = useState('');
	const [busy, setBusy] = useState(false);
	const [stale, setStale] = useState(false);
	const path = `${userPath(user.username)}/grants`;
	useEffect(() => {
		const controller = new AbortController();
		api(path, z.array(grantSchema), { signal: controller.signal }).then(rows => {
			if (!controller.signal.aborted) { setGrants(rows); setPlacement(rows.find(row => row.placement)?.placement ?? ''); }
		}).catch((failure: unknown) => { if (!controller.signal.aborted) setError(errorMessage(failure)); });
		return () => controller.abort();
	}, [path]);

	async function save(event: FormEvent<HTMLFormElement>) {
		event.preventDefault();
		if (!selected || selected.locked || !canEdit || busy || stale) return;
		const fields = new FormData(event.currentTarget);
		setBusy(true); setSaving(true); setError(''); setNotice('');
		try {
			await api(path, z.undefined(), json('PUT', {
				module: selected.module, name: selected.name, version: selected.version,
				active: status === 'none' ? null : status === 'active',
				add: fields.has('A'), edit: fields.has('E'), delete: fields.has('D'), print: fields.has('P'),
			}));
			setDirty(false);
			setSelected(undefined);
			setNotice('Permission saved.');
			try { setGrants(await api(path, z.array(grantSchema))); }
			catch (failure) { setStale(true); setError(`The permission was saved, but the list could not be refreshed. Reopen this user. ${errorMessage(failure)}`); }
		} catch (failure) { setError(errorMessage(failure)); }
		finally { setSaving(false); setBusy(false); }
	}

	return <div className="space-y-3">
		<h3 className="font-semibold">Company menu permissions</h3>
		<p className="text-sm text-muted-foreground">Grant parent menus first. Global, restricted, and administration menus are read-only.
			{canEdit ? ' Inactive keeps the action flags; Not granted removes the grant.' : ' Your current session can view but cannot change these permissions.'}</p>
		{!grants && !error && <p role="status">Loading permissions...</p>}
		{grants?.length === 0 && <p>No menus are configured.</p>}
		<form onSubmit={save}>
		{grants && grants.length > 0 && <div className="overflow-hidden rounded-md border">
			<div className={toolbar}>
				<label className="flex items-center gap-2 text-sm font-medium">Module
			<select className="rounded-md border bg-background p-2" value={placement} disabled={busy} onChange={event => {
				if (mayLeave()) { setDirty(false); setPlacement(event.target.value); setSelected(undefined); }
			}}>{[...new Set(grants.map(grant => grant.placement))].map(module => <option key={module} value={module}>{module || 'Uncategorized'}</option>)}</select>
				</label>
			</div>
			<div className="max-h-[52vh] overflow-auto" tabIndex={0} role="region" aria-label="Menu permission grid">
			<table className="w-full min-w-[44rem] text-left text-xs" aria-label="Company menu permissions">
			<thead className="erp-listing-head sticky top-0 z-10"><tr>
				<th scope="col" className="px-3 py-2">Menu</th><th scope="col" className="w-32 px-3 py-2">View</th>
				{actions.map(([key, label]) => <th key={key} scope="col" className="w-16 px-3 py-2 text-center">{label}</th>)}
				<th scope="col" className="w-36 px-3 py-2">Actions</th>
			</tr></thead><tbody>
				{grants.filter(grant => grant.placement === placement).map(grant => {
					const label = grant.label || grant.name;
					const editing = selected === grant;
					return <tr key={`${grant.module}:${grant.name}`} className={`erp-listing-row border-t ${editing ? '!bg-blue-50' : ''}`}>
						<th scope="row" className="px-3 py-1.5 font-medium">{label}
							{grant.parent && <span className="block font-normal text-muted-foreground">{grants.find(parent => parent.placement === placement && parent.name === grant.parent)?.label || grant.parent}</span>}</th>
						<td className="px-3 py-1.5">{editing ?
							<select aria-label={`View: ${label}`} className="w-full rounded-md border bg-white p-1.5" value={status} disabled={busy}
								onChange={event => {
									const value = event.target.value;
									if (value === 'none' || value === 'active' || value === 'inactive') {
										setStatus(value); setDirty(true);
									}
								}}>
								<option value="none">Not granted</option><option value="active">Active</option><option value="inactive">Inactive</option>
							</select> : <span className="whitespace-nowrap">{grant.active === null ? 'Not granted' : grant.active ? 'Active' : 'Inactive'}</span>}</td>
						{actions.map(([key, action]) => <td key={key} className="px-3 py-1.5 text-center">
							<input key={editing ? 'draft' : 'saved'} type="checkbox" className="erp-listing-checkbox align-middle" aria-label={`${action}: ${label}`}
								{...(editing ? { name: key, defaultChecked: grant.rights?.includes(key) ?? false, disabled: busy || status === 'none' } :
									{ checked: grant.rights?.includes(key) ?? false, disabled: true })} onChange={editing ? () => setDirty(true) : undefined} />
						</td>)}
						<td className="px-3 py-1.5">{editing ? <div className="flex gap-1">
							<Button type="submit" size="sm" disabled={busy}>{busy ? 'Saving...' : 'Save'}</Button>
							<Button type="button" size="sm" variant="outline" disabled={busy} onClick={() => {
								if (mayLeave()) { setDirty(false); setSelected(undefined); setError(''); }
							}}>Cancel</Button>
						</div> : grant.locked || !canEdit || stale ? <span className="whitespace-nowrap text-slate-500">Read-only</span> :
							<Button type="button" size="sm" variant="ghost" disabled={busy}
								aria-label={`Edit permissions for ${label}`} onClick={() => {
									if (mayLeave()) {
										setDirty(false); setSelected(grant); setStatus(viewState(grant.active)); setError(''); setNotice('');
									}
								}}><Pencil />Edit</Button>}</td>
					</tr>;
				})}
			</tbody></table>
			</div>
		</div>}
		</form>
		{notice && <p role="status" className="text-sm text-blue-800">{notice}</p>}
		{error && <p role="alert" className="text-sm text-destructive">{error}</p>}
	</div>;
}
