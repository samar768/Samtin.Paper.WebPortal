'use client';

import Link from 'next/link';
import { useEffect, useState } from 'react';
import { ChevronLeft, ChevronRight, DownloadCloud, Filter, LockKeyhole, Printer, RefreshCw, RotateCcw, Search, Settings2, Trash2, X } from 'lucide-react';
import { toast } from 'sonner';
import { z } from 'zod';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { useSession } from '@/components/poc-session';
import { api, emptySchema, errorMessage, fetchOrderPdf, orderSchema, rowsSchema, type DataRow, type Session } from '@/lib/poc-api';
import { useConfirmDialog } from '@/components/confirm-dialog';
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from '@/components/ui/dropdown-menu';
import { RecordCreateLink } from '@/components/record-create-link';
import { ListingSettings } from '@/components/listing-settings';
import { TransactionListingControls, TransactionListingPagination, TransactionListingRowMenu, TransactionListingSelection, TransactionListingTable, TransactionListingToolbar } from '@/components/transaction-listing';
import { useListingPreferences } from '@/lib/use-listing-preferences';
import { defaultListingPreferences, visibleListingColumns, type ListingDefinition, type ListingPreferences } from '@/lib/listing-preferences';
import { emptySelection, isListingRowSelected, listingCsv, toggleListingRow } from '@/lib/listing-selection';

const listing: ListingDefinition = {
	key: 'sales-orders', sortColumn: 'date',
	columns: [
		{ id: 'reference', label: 'Reference', width: 140 },
		{ id: 'buyer', label: 'Buyer', width: 300 },
		{ id: 'date', label: 'Date', width: 130 },
		{ id: 'gross', label: 'Gross amount', width: 160 },
		{ id: 'state', label: 'State', width: 130 },
	],
};
const statusOptions = [['', 'All statuses'], ['approved', 'Approved'], ['unapproved', 'Unapproved'], ['closed', 'Closed']] as const;
const closeReasonsSchema = z.array(z.object({ code: z.string(), name: z.string() }));
function orderStatus(row: DataRow) { return row.IsClosed === 'Y' ? 'Closed' : row.ApprovedBy?.trim() ? 'Approved' : 'Unapproved'; }
function download(blob: Blob, filename: string) {
	const url = URL.createObjectURL(blob);
	const link = document.createElement('a');
	link.href = url;
	link.download = filename;
	link.click();
	setTimeout(() => URL.revokeObjectURL(url), 1000);
}

export default function SalesOrdersListing({ active, openIds }: { active: boolean; openIds: ReadonlySet<string> }) {
	const session = useSession();
	return <PersonalizedSalesOrders key={session.contextVersion} session={session} active={active} openIds={openIds} />;
}

function PersonalizedSalesOrders({ session, active, openIds }: { session: Session; active: boolean; openIds: ReadonlySet<string> }) {
	const settings = useListingPreferences(listing);
	const [resetting, setResetting] = useState(false);
	const [resetError, setResetError] = useState('');
	if (!settings.preferences) return <section className="space-y-3 px-3 py-2 md:px-5">
		<h1 className="sr-only">Sales orders</h1>
		<p role={settings.error ? 'alert' : 'status'}>{settings.error || 'Loading your listing settings…'}</p>
		{settings.error && <div className="flex flex-wrap gap-2">
			<Button variant="outline" disabled={resetting} onClick={settings.retry}>Retry</Button>
			<Button variant="outline" disabled={resetting} onClick={async () => {
				setResetting(true); setResetError('');
				try { await settings.reset(); } catch (failure: unknown) { setResetError(errorMessage(failure)); }
				finally { setResetting(false); }
			}}>Reset my listing defaults</Button>
		</div>}
		{resetError && <p role="alert" className="text-red-700">{resetError}</p>}
	</section>;
	return <SalesOrdersList session={session} active={active} openIds={openIds} preferences={settings.preferences} onSave={settings.save} onReset={settings.reset} />;
}

function SalesOrdersList({ session, preferences, onSave, onReset, active, openIds }: {
	session: Session; preferences: ListingPreferences; active: boolean;
	openIds: ReadonlySet<string>;
	onSave: (value: ListingPreferences) => Promise<void>; onReset: () => Promise<void>;
}) {
	const [rows, setRows] = useState<DataRow[]>([]);
	const [search, setSearch] = useState('');
	const [filter, setFilter] = useState('');
	const [page, setPage] = useState(0);
	const [loading, setLoading] = useState(true);
	const [error, setError] = useState('');
	const [attempt, setAttempt] = useState(0);
	const [settingsOpen, setSettingsOpen] = useState(false);
	const [state, setState] = useState('');
	const [dateOrder, setDateOrder] = useState<'asc' | 'desc' | null>(null);
	const [selection, setSelection] = useState(emptySelection);
	const [busy, setBusy] = useState(false);
	const [actionError, setActionError] = useState('');
	const [closeDetails, setCloseDetails] = useState<{ id: string; label: string; version: string; commandId: string; reasons: z.infer<typeof closeReasonsSchema>; submittedReason?: string } | null>(null);
	const [reason, setReason] = useState('');
	const { confirm, dialog } = useConfirmDialog();
	const columns = visibleListingColumns(preferences);
	const labels = new Map(listing.columns.map(column => [column.id, column.label]));
	const rowSpacing = preferences.density === 'compact' ? 'px-3 py-1.5' : 'px-3 py-4';
	const tableWidth = columns.reduce((width, column) => width + column.width, 90);
	const sort = dateOrder ? 'date' : preferences.sortColumn;
	const direction = dateOrder ?? preferences.sortDirection;
	const query = new URLSearchParams({ search: filter, sort, direction, state }).toString();
	const selectionActive = selection.all || selection.ids.size > 0;
	const allSelected = selection.all && selection.ids.size === 0;
	const single = !selection.all && selection.ids.size === 1 ? [...selection.ids][0] : null;
	const visibleSingle = !loading && !error ? rows.find(row => row.DocId === single) : undefined;
	const controlsDisabled = busy || Boolean(closeDetails);
	const hasRows = !loading && !error && rows.some(row => Boolean(row.DocId));
	const contextHeaders = { 'X-ERP-Context': session.contextVersion };
	const mayDelete = (row: DataRow) => session.capabilities.delete && !session.readOnly && !row.ApprovedBy?.trim() && row.IsClosed !== 'Y' && !openIds.has(row.DocId ?? '');
	const mayClose = (row: DataRow) => session.capabilities.approve && !session.readOnly && row.IsClosed !== 'Y'
		&& row.ApprovedBy?.trim().toUpperCase() === session.username.trim().toUpperCase() && !openIds.has(row.DocId ?? '');
	function reloadFirst() { setPage(0); setLoading(true); setAttempt(value => value + 1); }
	function resetFilters() { setSearch(''); setFilter(''); setState(''); setDateOrder(null); setSelection(emptySelection); reloadFirst(); }
	function downloadCsv(records: DataRow[]) {
		const cells = (row: DataRow, id: string) => ({
			reference: row.RecId, buyer: row.Party, date: row.V_Date, gross: row.GAmount, state: orderStatus(row),
		})[id as 'reference' | 'buyer' | 'date' | 'gross' | 'state'] ?? '';
		if (!records.length) throw new Error('No matching orders to export.');
		const csv = listingCsv([columns.map(column => labels.get(column.id) ?? column.id), ...records.map(row => columns.map(column => cells(row, column.id)))]);
		download(new Blob(['\uFEFF', csv], { type: 'text/csv;charset=utf-8' }), 'Sales-Orders.csv');
	}
	async function runAction(action: () => Promise<void>) {
		setBusy(true); setActionError('');
		try { await action(); }
		catch (failure) { setActionError(errorMessage(failure)); }
		finally { setBusy(false); }
	}
	async function act(kind: 'delete' | 'pdf' | 'close', row: DataRow) {
		const id = row.DocId;
		if (!id) return;
		const label = row.RecId || id;
		const path = `/orders/${encodeURIComponent(id)}`;
		await runAction(async () => {
			const order = await api(path, orderSchema, { headers: contextHeaders });
			if (kind === 'pdf') {
				if (!order.canPrintPdf) throw new Error('Print PDF is not enabled for this order.');
				download(await fetchOrderPdf(id, undefined, contextHeaders), 'Sales-Order.pdf');
				return;
			}
			if (!order.version) throw new Error('The order version is unavailable. Refresh the listing and try again.');
			if (kind === 'delete') {
				if (order.locked) throw new Error(order.lockReason || 'This order cannot be deleted.');
				if (!await confirm({ tone: 'danger', title: 'Delete sales order?', confirmLabel: 'Delete', message: `Permanently delete order ${label}?` })) return;
				await api(path, emptySchema, { method: 'DELETE', headers: contextHeaders, body: JSON.stringify({ version: order.version }) });
				changed(`Sales order ${label} deleted`);
			} else {
				const reasons = await api(`${path}/close-reasons`, closeReasonsSchema, { headers: contextHeaders });
				if (!reasons.length) throw new Error('No ERP close reasons are configured.');
				setReason(''); setCloseDetails({ id, label, version: order.version, commandId: crypto.randomUUID(), reasons });
			}
		});
	}
	function changed(message: string) {
		toast.success(message);
		setSelection(emptySelection);
		window.dispatchEvent(new Event('poc:tasks-changed'));
		reloadFirst();
	}
	function settingsApplied(next: ListingPreferences) {
		if (page !== 0 || dateOrder || next.pageSize !== preferences.pageSize || next.sortColumn !== preferences.sortColumn || next.sortDirection !== preferences.sortDirection)
			reloadFirst();
		setDateOrder(null);
	}
	useEffect(() => {
		const controller = new AbortController();
		api(`/orders?${query}&page=${page}&pageSize=${preferences.pageSize}`, rowsSchema, { signal: controller.signal })
			.then((records) => { setRows(records); setError(''); setLoading(false); })
			.catch((failure: unknown) => { if (!controller.signal.aborted) { setError(errorMessage(failure)); setLoading(false); } });
		return () => controller.abort();
	}, [query, page, attempt, preferences.pageSize]);
	useEffect(() => {
		const refresh = () => { setSelection(emptySelection); setLoading(true); setAttempt(value => value + 1); };
		window.addEventListener('poc:sales-orders-changed', refresh);
		return () => window.removeEventListener('poc:sales-orders-changed', refresh);
	}, []);
	return <section className="erp-listing">
		<h1 className="sr-only">Sales orders</h1>
		{dialog}
		<TransactionListingToolbar label="Sales order actions">
			<TransactionListingControls>
				{session.capabilities.add && <RecordCreateLink href="/dashboard/sale-order/new" label="New sales order" compact />}
				{visibleSingle && session.capabilities.print && <Button variant="secondary" className="rounded-full bg-[#2bbf57] text-[#112a19] hover:bg-[#26ad4e]" size="icon-sm" aria-label="Print selected order PDF" title="Print selected order PDF"
					disabled={controlsDisabled} onClick={() => void act('pdf', visibleSingle)}><Printer /></Button>}
				{visibleSingle && mayDelete(visibleSingle) && <Button variant="destructive" className="rounded-full bg-[#de2f2f] text-white hover:bg-[#bd2727]" size="icon-sm" aria-label="Delete selected order" title="Delete selected order"
					disabled={controlsDisabled} onClick={() => void act('delete', visibleSingle)}><Trash2 /></Button>}
				<form className="flex min-w-0 grow basis-32 items-center gap-1 sm:max-w-72" role="search" aria-label="Search sales orders" onSubmit={(event) => {
					event.preventDefault(); if (controlsDisabled) return;
					if (filter !== search) setSelection(emptySelection);
					setFilter(search); reloadFirst();
				}}>
					<Button type="submit" size="icon-sm" variant="ghost" disabled={controlsDisabled} aria-label="Search" title="Search orders"><Search className="size-4" /></Button>
					<Input className="h-8 min-w-0 bg-white text-xs md:text-xs" aria-label="Search order reference or buyer" placeholder="Search" value={search}
						maxLength={100} onChange={(event) => setSearch(event.target.value)} />
					{(search || filter) && <Button type="button" size="icon-sm" variant="ghost" disabled={controlsDisabled} aria-label="Clear search" title="Clear search" onClick={() => {
						setSearch(''); setFilter(''); setSelection(emptySelection); reloadFirst();
					}}><X className="size-4" /></Button>}
				</form>
				<DropdownMenu><DropdownMenuTrigger asChild>
					<Button size="icon-sm" variant="ghost" aria-label="Filter orders by status" title="Filter orders by status"
						data-filter-active={Boolean(state)} disabled={controlsDisabled}><Filter /></Button>
				</DropdownMenuTrigger><DropdownMenuContent align="start">
					{statusOptions.map(([value, label]) => <DropdownMenuItem key={value} onSelect={() => {
						if (state !== value) { setState(value); setSelection(emptySelection); reloadFirst(); }
					}}>{label}{state === value && <span className="ml-auto text-xs text-slate-500">Current</span>}</DropdownMenuItem>)}
				</DropdownMenuContent></DropdownMenu>
				<Button size="icon-sm" variant="ghost" disabled={controlsDisabled} aria-label="Reset search and filters" title="Reset search and filters"
					onClick={resetFilters}><RotateCcw /></Button>
				<Button size="icon-sm" variant="ghost" disabled={loading || controlsDisabled} aria-label="Refresh orders" title="Refresh orders" onClick={() => {
					setSelection(emptySelection); setLoading(true); setAttempt((value) => value + 1);
				}}><RefreshCw className={`size-4 ${loading ? 'animate-spin' : ''}`} /></Button>
				{session.capabilities.print && <DropdownMenu><DropdownMenuTrigger asChild>
					<Button size="icon-sm" variant="ghost" disabled={loading || controlsDisabled || Boolean(error)} aria-label="Export orders" title="Export orders"><DownloadCloud /></Button>
				</DropdownMenuTrigger><DropdownMenuContent align="start">
					<DropdownMenuItem disabled={!hasRows} onSelect={() => void runAction(async () => downloadCsv(rows))}>Current page (CSV)</DropdownMenuItem>
					<DropdownMenuItem disabled={!selectionActive} onSelect={() => void runAction(async () => {
						const records = await api(`/orders/export?${query}`, rowsSchema, { headers: contextHeaders });
						downloadCsv(records.filter(row => row.DocId && isListingRowSelected(selection, row.DocId)));
					})}>Selected orders (CSV)</DropdownMenuItem>
				</DropdownMenuContent></DropdownMenu>}
			</TransactionListingControls>
			<TransactionListingPagination label="Sales order pagination">
				<DropdownMenu><DropdownMenuTrigger asChild>
					<Button size="sm" variant="ghost" disabled={controlsDisabled} aria-label="Result range and date order" className="h-8 px-1 text-xs font-normal tabular-nums">
						<span role="status">{loading ? 'Loading orders…' : !error && (rows.length
							? `${page * preferences.pageSize + 1}–${page * preferences.pageSize + rows.length}` : '0 orders')}</span>
					</Button>
				</DropdownMenuTrigger><DropdownMenuContent align="end">
					<DropdownMenuItem onSelect={() => { setDateOrder('desc'); reloadFirst(); }}>Newest first</DropdownMenuItem>
					<DropdownMenuItem onSelect={() => { setDateOrder('asc'); reloadFirst(); }}>Oldest first</DropdownMenuItem>
				</DropdownMenuContent></DropdownMenu>
				<Button variant="outline" size="icon-sm" aria-label="Previous page" title="Previous page"
					disabled={loading || controlsDisabled || page === 0} onClick={() => { setLoading(true); setPage((value) => value - 1); }}><ChevronLeft /></Button>
				<span className="whitespace-nowrap px-1 text-xs text-slate-600">Page {page + 1}</span>
				<Button variant="outline" size="icon-sm" aria-label="Next page" title="Next page"
					disabled={loading || controlsDisabled || Boolean(error) || rows.length < preferences.pageSize || page >= 10000} onClick={() => { setLoading(true); setPage((value) => value + 1); }}><ChevronRight /></Button>
			</TransactionListingPagination>
			<Button size="icon-sm" variant="ghost" disabled={controlsDisabled} aria-label="Listing settings" title="Customize this listing" onClick={() => setSettingsOpen(true)}><Settings2 className="size-4" /></Button>
		</TransactionListingToolbar>
		{selectionActive && <div className="erp-listing-selection flex flex-wrap items-center gap-x-3 px-3 py-1 text-xs md:px-5">
			<span role="status">{selection.all ? `All matching orders selected${selection.ids.size ? ` (excluding ${selection.ids.size})` : ''}` : `${selection.ids.size} selected`}</span>
			<button type="button" disabled={controlsDisabled} className="underline" onClick={() => setSelection(emptySelection)}>Clear selection</button>
		</div>}
		{actionError && !closeDetails && <p role="alert" className="px-3 py-2 text-red-700 md:px-5">{actionError}</p>}
		{active && closeDetails && <Dialog open onOpenChange={open => { if (!open && !busy) { setCloseDetails(null); setActionError(''); } }}>
			<DialogContent>
				<DialogHeader><DialogTitle>Close order {closeDetails.label}</DialogTitle>
					<DialogDescription>All remaining open lines will be closed with the reason you choose. Already-closed lines will not change.</DialogDescription>
				</DialogHeader>
				<label className="grid gap-1 text-sm">Close reason
					<select className="h-9 rounded-sm border bg-white px-2" value={reason} disabled={busy || Boolean(closeDetails.submittedReason)} onChange={event => setReason(event.target.value)}>
						<option value="">Choose a reason</option>
						{closeDetails.reasons.map(item => <option key={item.code} value={item.code}>{item.name}</option>)}
					</select>
				</label>
				{actionError && <p role="alert" className="text-sm text-red-700">{actionError}</p>}
				<DialogFooter><Button variant="outline" disabled={busy} onClick={() => { setCloseDetails(null); setActionError(''); }}>Cancel</Button>
					<Button disabled={busy || !reason || openIds.has(closeDetails.id)} onClick={() => void runAction(async () => {
						const submittedReason = closeDetails.submittedReason ?? reason;
						setCloseDetails({ ...closeDetails, submittedReason });
						await api(`/orders/${encodeURIComponent(closeDetails.id)}/close`, emptySchema, {
							method: 'POST', headers: contextHeaders, body: JSON.stringify({ version: closeDetails.version, reasonCode: submittedReason, commandId: closeDetails.commandId }),
						});
						setCloseDetails(null); changed(`Sales order ${closeDetails.label} closed`);
					})}>Close order</Button></DialogFooter>
			</DialogContent>
		</Dialog>}
		{session.readOnly && <p className="border-b border-amber-100 bg-amber-50 px-3 py-1.5 text-xs text-amber-800 md:px-5">Read-only financial year/site</p>}
		{active && settingsOpen && <ListingSettings definition={listing} value={preferences} onClose={() => setSettingsOpen(false)}
			onSave={async next => { await onSave(next); settingsApplied(next); }}
			onReset={async () => { await onReset(); settingsApplied(defaultListingPreferences(listing)); }} />}
		{error && <div role="alert" className="px-3 py-2 text-red-700 md:px-5">{error} <Button variant="outline" onClick={() => {
			setLoading(true); setAttempt((value) => value + 1);
		}}>Retry</Button></div>}
		{!loading && !error && <TransactionListingTable label="Sales orders" minWidth={tableWidth}
			empty={!rows.length && <p className="p-6 text-slate-400">No authorized matching orders.</p>}>
			<colgroup><col style={{ width: 40 }} /><col style={{ width: 50 }} />{columns.map(column => <col key={column.id} style={{ width: column.width }} />)}</colgroup>
			<thead className="erp-listing-head text-left">
				<tr><th scope="col" className="text-center"><TransactionListingSelection label="Select all matching orders across all pages"
					checked={allSelected} indeterminate={selectionActive && !allSelected} disabled={!hasRows || controlsDisabled}
					onChange={checked => setSelection(checked ? { all: true, ids: new Set() } : emptySelection)} /></th>
					<th scope="col">Action</th>{columns.map(column => <th className={`px-3 py-2 ${column.id === 'gross' ? 'text-right' : ''}`} scope="col" key={column.id}>{labels.get(column.id)}</th>)}</tr>
			</thead><tbody>{rows.map(row => {
				const id = row.DocId;
				const href = id ? `/dashboard/sale-order/${encodeURIComponent(id)}` : undefined;
				const selected = Boolean(id && isListingRowSelected(selection, id));
				return <tr key={id ?? row.RecId} data-selected={selected} className="erp-listing-row border-t">
				<td className="text-center"><TransactionListingSelection label={`Select order ${row.RecId || id || ''}`}
					checked={selected} disabled={!id || controlsDisabled} onChange={() => { if (id) setSelection(value => toggleListingRow(value, id)); }} /></td>
				<td>{href && <TransactionListingRowMenu label={`Actions for order ${row.RecId || id}`} disabled={controlsDisabled}>
					{session.capabilities.delete && <DropdownMenuItem variant="destructive" disabled={!mayDelete(row)} onSelect={() => void act('delete', row)}><Trash2 />Delete</DropdownMenuItem>}
					{session.capabilities.print && <DropdownMenuItem onSelect={() => void act('pdf', row)}><Printer />PDF</DropdownMenuItem>}
					{session.capabilities.approve && <DropdownMenuItem disabled={!mayClose(row)} onSelect={() => void act('close', row)}><LockKeyhole />Close order</DropdownMenuItem>}
					{(!columns.some(column => column.id === 'reference') ||
						(!session.capabilities.delete && !session.capabilities.print && !session.capabilities.approve)) &&
						<DropdownMenuItem asChild><Link href={href}>Open order</Link></DropdownMenuItem>}
				</TransactionListingRowMenu>}</td>
				{columns.map(column => <td className={`${rowSpacing} break-words ${column.id === 'gross' ? 'text-right tabular-nums' : ''}`} key={column.id}>
					{column.id === 'reference' ? href ? <Link className="erp-listing-reference font-medium hover:underline" href={href}>{row.RecId}</Link> : row.RecId
						: column.id === 'date' ? row.V_Date
							: column.id === 'buyer' ? row.Party
								: column.id === 'gross' ? row.GAmount ?? '0'
									: <span className="erp-listing-status" data-status={orderStatus(row)}>{orderStatus(row)}</span>}
				</td>)}
			</tr>; })}</tbody>
		</TransactionListingTable>}
	</section>;
}
