'use client';

import Link from 'next/link';
import { useEffect, useState } from 'react';
import { createPortal } from 'react-dom';
import { useRouter } from 'next/navigation';
import { ChevronLeft, ChevronRight, Filter, RefreshCw, RotateCcw, Search, X } from 'lucide-react';
import { z } from 'zod';
import { useConfirmDialog } from '@/components/confirm-dialog';
import { GridScrollViewport } from '@/components/grid-scroll-viewport';
import { RecordActionBar } from '@/components/record-action-bar';
import { RecordCreateLink } from '@/components/record-create-link';
import { TransactionFields, TransactionHeading } from '@/components/transaction-form';
import { TransactionListingControls, TransactionListingPagination, TransactionListingRowMenu, TransactionListingSelection, TransactionListingTable, TransactionListingToolbar } from '@/components/transaction-listing';
import { WorkspaceTabStrip } from '@/components/workspace-tab-strip';
import { Button } from '@/components/ui/button';
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from '@/components/ui/dropdown-menu';
import { Input } from '@/components/ui/input';
import { emptySelection, isListingRowSelected, toggleListingRow } from '@/lib/listing-selection';
import { api, errorMessage, rowsSchema, type DataRow } from '@/lib/poc-api';
import { salesInvoiceHref, type EntryProfile, type salesInvoiceView } from '@/lib/sales-invoice-route';
import { InvoiceDraftForm } from './InvoiceDraftForm';
import SalesInvoiceForm from './SalesInvoiceForm';
import { invoiceProfiles, isEntryProfile } from './invoice-profiles';

const listingSchema = z.object({
	profiles: z.array(z.object({ id: z.string(), label: z.string() })),
	rows: rowsSchema,
	hasNext: z.boolean(),
	addProfiles: z.array(z.string()).optional(),
});
const invoiceSchema = z.object({
	classification: z.enum(['reel', 'sheet', 'unresolved']),
	header: rowsSchema.element,
	lines: rowsSchema,
});
const headerFields = [
	['RecId', 'Invoice reference'], ['V_Type', 'Voucher'], ['V_Date', 'Date'], ['Party', 'Buyer'], ['PartyCode', 'Buyer code'],
	['PartyAddress', 'Address code'], ['ConsigneeName', 'Consignee'], ['Consignee', 'Consignee code'], ['SerialNo', 'Serial no.'], ['BookNo', 'Book no.'],
	['GAmount', 'Gross amount'], ['TaxAmt', 'Tax amount'], ['NAmount', 'Net amount'],
	['GRNo', 'GR no.'], ['GRDate', 'GR date'], ['Transporter', 'Transporter code'], ['Through', 'Through'],
	['DeliveryName', 'Delivery at'], ['DeliveryAt', 'Delivery at code'], ['VehicleNo', 'Vehicle no.'],
	['FromName', 'From place'], ['FromPlace', 'From place code'], ['ToName', 'To place'], ['ToPlace', 'To place code'],
	['Godown', 'Godown code'], ['GIDocId', 'Gate document'], ['PrepDate', 'Preparation date'], ['PrepTime', 'Preparation time'],
	['RemDate', 'Removal date'], ['RemTime', 'Removal time'], ['FormCode', 'Form code'], ['Form31No', 'Form 31 no.'],
	['SupplimentYN', 'Supplementary'], ['RefInvNo', 'Reference invoice'], ['RefOrdDocId', 'Reference order'],
	['KantaWT', 'Weighbridge weight'],
] as const;
const commonColumns = [['V_SNo', 'Line'], ['ItemCode', 'Item code'], ['ItemName', 'Item'], ['ItemDesc', 'Description']] as const;
const paperColumns = [['SizeReel', 'Width'], ['SizeHeight', 'Height'], ['SizeUnit', 'Size unit'], ['GSM', 'GSM code'], ['BF', 'BF code']] as const;
const sheetColumns = [['Grain', 'Grain'], ['RimWeight', 'Ream weight'], ['RimPerBndl', 'Reams per bundle'], ['Sheets', 'Sheets']] as const;
const unitColumns = [['SecondryUnit', 'Secondary unit'], ['XBaseRate', 'Conversion factor'], ['SECURate', 'Secondary rate']] as const;
const closingColumns = [['Rate', 'Rate'], ['Amount', 'Amount'], ['OrdDocID', 'Order document'], ['ReelFromDocId', 'Stock source document']] as const;
const pageSize = 25;

function stateLabel(row: DataRow) {
	if (row.ISGSTCancelled === '1') return 'Cancelled';
	if (row.Transfered === 'Y') return 'Transferred';
	return row.ApprovedBy?.trim() ? 'Approved' : 'Unapproved';
}

function entryLabel(entry: string | null) {
	switch (entry?.trim().toUpperCase()) {
		case 'SB': return 'Reel';
		case 'SBS': return 'Sheet';
		default: return 'General / Other (unresolved)';
	}
}

function valueLabel(key: string, value: string | null) {
	return value ? (key.endsWith('Date') || key === 'V_Date' ? value.slice(0, 10) : value) : '—';
}

type InvoiceView = ReturnType<typeof salesInvoiceView>;
type Editor = Extract<InvoiceView, { kind: 'draft' | 'record' }>;
type Entry = Editor & { dirty?: boolean; busy?: boolean; label?: string };
const draftLabel = (profile: EntryProfile | 'general') => profile === 'general' ? 'General' : invoiceProfiles[profile].title;
// Saved rows open in the form of their Windows entry type; SBO rows keep the listing's profile (General and Other share it).
const rowProfile = (profile: string, row: DataRow) => profile ||
	({ SB: 'reel', SBS: 'sheet' } as Record<string, string>)[row.EntryType?.trim().toUpperCase() ?? ''] || '';

export default function SalesInvoiceWorkspace({ view, headerTarget, contextVersion }: {
	view: InvoiceView; headerTarget: HTMLDivElement | null; contextVersion: string;
}) {
	const router = useRouter();
	const { confirm, dialog } = useConfirmDialog();
	const [entries, setEntries] = useState<Entry[]>([]);
	const [listingProfile, setListingProfile] = useState<string>();
	const [closing, setClosing] = useState<string>();
	const [listRevision, setListRevision] = useState(0);
	const visible = view.kind !== 'outside';
	const activeKey = view.kind === 'record' || view.kind === 'draft' ? view.key : undefined;
	if (closing && closing !== activeKey) setClosing(undefined);
	if (visible && (listingProfile === undefined || view.kind === 'list') && listingProfile !== view.profile)
		setListingProfile(view.profile);
	if ((view.kind === 'record' || view.kind === 'draft') && closing !== view.key && !entries.some(entry => entry.key === view.key))
		setEntries([...entries, view]);

	const dirty = entries.some(entry => entry.dirty);
	const busy = entries.some(entry => entry.busy);
	useEffect(() => {
		if (!dirty && !busy) return;
		const warn = (event: BeforeUnloadEvent) => event.preventDefault();
		const guard = (event: Event) => {
			if (busy || !window.confirm('Discard unsaved changes in your open Sales Invoice tabs?')) event.preventDefault();
		};
		window.addEventListener('beforeunload', warn);
		window.addEventListener('poc:before-navigation', guard);
		return () => {
			window.removeEventListener('beforeunload', warn);
			window.removeEventListener('poc:before-navigation', guard);
		};
	}, [busy, dirty]);

	function update(key: string, patch: Pick<Entry, 'busy' | 'dirty' | 'label'>) {
		setEntries(current => current.some(entry => entry.key === key && (
			('dirty' in patch && entry.dirty !== patch.dirty) || ('busy' in patch && entry.busy !== patch.busy) ||
			('label' in patch && entry.label !== patch.label)
		)) ? current.map(entry => entry.key === key ? { ...entry, ...patch } : entry) : current);
	}
	async function close(entry: Entry) {
		if (entry.busy || (entry.dirty && !await confirm({
			title: 'Discard invoice draft?', message: 'Your unsaved inputs will be lost.', confirmLabel: 'Discard draft', tone: 'danger',
		}))) return;
		if (entry.key === activeKey) {
			setClosing(entry.key);
			router.replace(salesInvoiceHref(listingProfile ?? entry.profile), { scroll: false });
		}
		setEntries(current => current.filter(value => value.key !== entry.key));
	}
	function leave(entry: Entry, href: string) {
		setClosing(entry.key);
		setEntries(current => current.filter(value => value.key !== entry.key));
		setListRevision(value => value + 1);
		router.replace(href, { scroll: false });
	}

	if (listingProfile === undefined) return null;
	const listHref = salesInvoiceHref(listingProfile);
	return <section hidden={!visible} inert={!visible}>
		{dialog}
		{visible && headerTarget && createPortal(<WorkspaceTabStrip label="Sales invoice workspace tabs"
			pinned={{ key: 'list', label: 'Sales Invoices', href: listHref, active: view.kind === 'list' }}
			tabs={entries.map(entry => ({
				key: entry.key, href: salesInvoiceHref(entry.profile, entry), active: entry.key === activeKey,
				label: entry.kind === 'record' ? entry.label ?? 'Sales Invoice' : `Add ${draftLabel(entry.draftProfile)} Invoice`,
				busy: entry.busy, dirty: entry.dirty, close: () => close(entry),
			}))} />, headerTarget)}
		<div hidden={view.kind !== 'list'} inert={view.kind !== 'list'}>
			<InvoiceList key={`${listingProfile}:${listRevision}`} profile={listingProfile} contextVersion={contextVersion} />
		</div>
		{view.kind === 'invalid' && <p role="alert">Invalid Sales Invoice URL. <Link href={listHref}>Return to Sales Invoices</Link>.</p>}
		{entries.map(entry => {
			const form = entry.kind === 'draft' ? entry.draftProfile : entry.profile;
			return <div key={entry.key} hidden={entry.key !== activeKey} inert={entry.key !== activeKey}>
			{isEntryProfile(form)
				? <SalesInvoiceForm profile={invoiceProfiles[form]} id={entry.kind === 'record' ? entry.id : undefined} contextVersion={contextVersion}
					listHref={listHref} active={entry.key === activeKey} onStatus={status => update(entry.key, status)}
					onSaved={id => leave(entry, salesInvoiceHref(form, { id }))}
					onDeleted={() => leave(entry, salesInvoiceHref(listingProfile ?? form))}
					onNew={() => router.push(salesInvoiceHref(form, { draft: crypto.randomUUID() }), { scroll: false })} />
				: entry.kind === 'draft' ? <InvoiceDraftEntry contextVersion={contextVersion} listHref={listHref}
				onClose={() => void close(entry)} onStatus={(dirty, busy) => update(entry.key, { dirty, busy })} />
				: <InvoiceDetail {...entry} listHref={listHref} contextVersion={contextVersion}
					onLabel={label => update(entry.key, { label })} onClose={() => void close(entry)} />}
		</div>; })}
	</section>;
}

function InvoiceDraftEntry({ contextVersion, ...props }: Parameters<typeof InvoiceDraftForm>[0]) {
	const [access, setAccess] = useState<{ allowed: boolean; message?: string }>();
	const [attempt, setAttempt] = useState(0);
	useEffect(() => {
		const controller = new AbortController();
		api('/invoices?profile=general&pageSize=10', listingSchema, { headers: { 'X-ERP-Context': contextVersion }, signal: controller.signal })
			.then(value => { if (!controller.signal.aborted) setAccess({ allowed: value.addProfiles?.includes('general') === true }); })
			.catch((failure: unknown) => { if (!controller.signal.aborted) setAccess({ allowed: false, message: errorMessage(failure) }); });
		return () => controller.abort();
	}, [attempt, contextVersion]);
	if (!access) return <p role="status">Checking General invoice access…</p>;
	if (!access.allowed) return <p role="alert">{access.message ?? 'General invoice Add access is not available in this workspace.'}
		{access.message && <Button variant="outline" size="sm" onClick={() => { setAccess(undefined); setAttempt(value => value + 1); }}>Retry</Button>}</p>;
	return <InvoiceDraftForm contextVersion={contextVersion} {...props} />;
}

function InvoiceList({ profile, contextVersion }: { profile: string; contextVersion: string }) {
	const [search, setSearch] = useState('');
	const [filter, setFilter] = useState('');
	const [page, setPage] = useState(0);
	const [oldestFirst, setOldestFirst] = useState(false);
	const [attempt, setAttempt] = useState(0);
	const [loading, setLoading] = useState(true);
	const [error, setError] = useState('');
	const [result, setResult] = useState<z.infer<typeof listingSchema>>();
	const [selection, setSelection] = useState(emptySelection);

	useEffect(() => {
		const controller = new AbortController();
		const query = new URLSearchParams({ profile, search: filter, page: String(page), pageSize: String(pageSize), oldestFirst: String(oldestFirst) });
		api(`/invoices?${query}`, listingSchema, { headers: { 'X-ERP-Context': contextVersion }, signal: controller.signal })
			.then(value => { if (!controller.signal.aborted) { setResult(value); setError(''); setLoading(false); } })
			.catch((failure: unknown) => { if (!controller.signal.aborted) { setError(errorMessage(failure)); setLoading(false); } });
		return () => controller.abort();
	}, [attempt, contextVersion, filter, oldestFirst, page, profile]);

	function reload() { setSelection(emptySelection); setLoading(true); setAttempt(value => value + 1); }
	function firstPage() { setPage(0); reload(); }
	const rows = result?.rows ?? [];
	const selectionActive = selection.all || selection.ids.size > 0;
	const canAdd = result?.addProfiles?.includes(profile || 'general') === true;
	const addLabel = draftLabel(isEntryProfile(profile) ? profile : 'general');
	return <section className="erp-listing" aria-label="Sales Invoices">
		<h1 className="sr-only">Sales invoices</h1>
		<TransactionListingToolbar label="Sales invoice listing controls">
			<TransactionListingControls>
			{!loading && !error && canAdd &&
				<RecordCreateLink compact href={salesInvoiceHref(profile)} label={`Add ${addLabel} Invoice`}
					getDraftHref={() => salesInvoiceHref(profile, { draft: crypto.randomUUID() })} />}
			<form className="flex min-w-0 grow basis-32 items-center gap-1 sm:max-w-72" role="search" aria-label="Search sales invoices" onSubmit={event => {
				event.preventDefault(); setFilter(search.trim()); firstPage();
			}}>
				<Button type="submit" size="icon-sm" variant="ghost" aria-label="Find invoice" title="Find invoice"><Search className="size-4" /></Button>
				<Input className="h-8 min-w-0 bg-white text-xs md:text-xs" aria-label="Search reference, buyer, voucher or serial number"
					placeholder="Search" maxLength={100} value={search} onChange={event => setSearch(event.currentTarget.value)} />
				{(search || filter) && <Button size="icon-sm" variant="ghost" type="button" aria-label="Clear search" title="Clear search"
					onClick={() => { setSearch(''); setFilter(''); firstPage(); }}><X /></Button>}
			</form>
			{result && <DropdownMenu><DropdownMenuTrigger asChild>
				<Button size="icon-sm" variant="ghost" aria-label="Filter invoices by profile" title="Filter invoices by profile"
					data-filter-active={Boolean(profile)} disabled={loading}><Filter /></Button>
			</DropdownMenuTrigger><DropdownMenuContent align="start">
				<DropdownMenuItem asChild><Link href={salesInvoiceHref('')}>All authorized profiles</Link></DropdownMenuItem>
				{result.profiles.map(option => <DropdownMenuItem key={option.id} asChild>
					<Link href={salesInvoiceHref(option.id)}>{option.label}{profile === option.id ? ' (current)' : ''}</Link>
				</DropdownMenuItem>)}
			</DropdownMenuContent></DropdownMenu>}
			<Button size="icon-sm" variant="ghost" aria-label="Reset search and filters" title="Reset search and filters"
				onClick={() => { setSearch(''); setFilter(''); setOldestFirst(false); firstPage(); }}><RotateCcw /></Button>
			<Button size="icon-sm" variant="ghost" aria-label="Refresh invoices" title="Refresh invoices" disabled={loading} onClick={reload}>
				<RefreshCw className={`size-4 ${loading ? 'animate-spin' : ''}`} /></Button>
			</TransactionListingControls>
			<TransactionListingPagination label="Invoice pagination">
				<DropdownMenu><DropdownMenuTrigger asChild>
					<Button size="sm" variant="ghost" aria-label="Result range and date order" className="h-8 px-1 text-xs font-normal tabular-nums">
						<span role="status">{loading ? 'Loading invoices…' : error ? 'Search unavailable' : rows.length
							? `${page * pageSize + 1}–${page * pageSize + rows.length}` : '0 invoices'}</span>
					</Button>
				</DropdownMenuTrigger><DropdownMenuContent align="end">
					<DropdownMenuItem onSelect={() => { setOldestFirst(false); firstPage(); }}>Newest first</DropdownMenuItem>
					<DropdownMenuItem onSelect={() => { setOldestFirst(true); firstPage(); }}>Oldest first</DropdownMenuItem>
				</DropdownMenuContent></DropdownMenu>
				<Button size="icon-sm" variant="outline" aria-label="Previous page" disabled={loading || page === 0}
					onClick={() => { setLoading(true); setPage(value => value - 1); }}><ChevronLeft /></Button>
				<span className="whitespace-nowrap px-1 text-xs text-slate-600">Page {page + 1}</span>
				<Button size="icon-sm" variant="outline" aria-label="Next page" disabled={loading || Boolean(error) || !result?.hasNext || page >= 10000}
					onClick={() => { setLoading(true); setPage(value => value + 1); }}><ChevronRight /></Button>
			</TransactionListingPagination>
		</TransactionListingToolbar>
		{selectionActive && <div className="erp-listing-selection flex flex-wrap items-center gap-x-3 px-3 py-1 text-xs md:px-5">
			<span role="status">{selection.all ? `All matching invoices selected${selection.ids.size ? ` (excluding ${selection.ids.size})` : ''}` : `${selection.ids.size} selected`}</span>
			<Button size="sm" variant="ghost" className="h-7" onClick={() => setSelection(emptySelection)}>Clear selection</Button>
		</div>}
		<p className="border-b border-amber-100 bg-amber-50 px-3 py-1.5 text-xs text-amber-800 md:px-5">
			{isEntryProfile(profile)
				? canAdd ? `${addLabel} invoices can be added, edited and deleted. Saving posts stock, the tax form entry, terms, tax structure and ledger as the Windows ERP does.`
					: `${addLabel} invoices open for viewing. Add, Edit and Delete follow your Windows menu rights in a writable workspace.`
				: canAdd
				? `${addLabel} invoices can be drafted and previewed. Saving, posting and reversal are not enabled.`
				: 'Read-only. Invoice entry, posting and reversal are not enabled.'}
		</p>
		{!loading && error && <p role="alert" className="px-3 py-2 text-sm text-red-700 md:px-5">{error} <Button size="sm" variant="outline" onClick={reload}>Retry</Button></p>}
		{!loading && !error && <TransactionListingTable label="Sales invoices" minWidth={1050}
			empty={!rows.length && <p className="p-6 text-slate-400">No authorized matching invoices.</p>}>
				<colgroup>{[40, 50, 140, 230, 110, 125, 95, 85, 80, 95].map((width, index) => <col key={index} style={{ width }} />)}</colgroup>
				<thead className="erp-listing-head text-left"><tr>
					<th scope="col" className="text-center"><TransactionListingSelection label="Select all matching invoices across all pages"
						checked={selection.all && !selection.ids.size} indeterminate={selectionActive && !(selection.all && !selection.ids.size)}
						disabled={!rows.length} onChange={checked => setSelection(checked ? { all: true, ids: new Set<string>() } : emptySelection)} /></th>
					<th scope="col">Action</th>
					{['Reference', 'Buyer', 'Date', 'Gross amount', 'State', 'Voucher', 'Serial no.', 'Profile'].map(label =>
						<th scope="col" key={label} className={`px-3 py-2 ${label === 'Gross amount' ? 'text-right' : ''}`}>{label}</th>)}
				</tr></thead>
				<tbody>{rows.map(row => {
					const id = row.DocId;
					const label = row.RecId || id;
					const href = id ? salesInvoiceHref(rowProfile(profile, row), { id }) : undefined;
					const selected = Boolean(id && isListingRowSelected(selection, id));
					return <tr key={id ?? label} data-selected={selected} className="erp-listing-row border-t">
					<td className="text-center"><TransactionListingSelection label={`Select invoice ${label ?? ''}`} checked={selected} disabled={!id}
						onChange={() => { if (id) setSelection(value => toggleListingRow(value, id)); }} /></td>
					<td>{href && <TransactionListingRowMenu label={`Actions for invoice ${label}`}>
						<DropdownMenuItem asChild><Link href={href}>Open invoice</Link></DropdownMenuItem>
					</TransactionListingRowMenu>}</td>
					<td className="px-3 py-1.5">{href ? <Link className="erp-listing-reference font-medium hover:underline" href={href}>{label}</Link> : label}</td>
					<td className="px-3 py-1.5">{row.Party || row.PartyCode || '—'}</td>
					<td className="px-3 py-1.5">{row.V_Date}</td>
					<td className="px-3 py-1.5 text-right tabular-nums">{row.GAmount ?? '—'}</td>
					<td className="px-3 py-1.5"><span className="erp-listing-status" data-status={stateLabel(row)}>{stateLabel(row)}</span></td>
					<td className="px-3 py-1.5">{row.V_Type}</td>
					<td className="px-3 py-1.5">{row.SerialNo || '—'}</td>
					<td className="px-3 py-1.5">{entryLabel(row.EntryType)}</td>
				</tr>; })}</tbody>
		</TransactionListingTable>}
	</section>;
}

function InvoiceDetail({ id, listHref, profile, contextVersion, onClose, onLabel }: {
	id: string; listHref: string; profile: string; contextVersion: string; onClose: () => void; onLabel: (label: string) => void;
}) {
	const [invoice, setInvoice] = useState<z.infer<typeof invoiceSchema>>();
	const [error, setError] = useState('');
	const [attempt, setAttempt] = useState(0);

	useEffect(() => {
		const controller = new AbortController();
		api(`/invoices/record?${new URLSearchParams({ id, profile })}`, invoiceSchema, {
			headers: { 'X-ERP-Context': contextVersion }, signal: controller.signal,
		}).then(value => { if (!controller.signal.aborted) setInvoice(value); })
			.catch((failure: unknown) => { if (!controller.signal.aborted) setError(errorMessage(failure)); });
		return () => controller.abort();
	}, [attempt, contextVersion, id, profile]);
	const label = invoice?.header.RecId || id;
	useEffect(() => { if (invoice) onLabel(label); }, [invoice, label, onLabel]);

	const unresolved = invoice?.classification === 'unresolved';
	const sheet = invoice?.classification === 'sheet';
	const columns = [
		...commonColumns, ['Qty', unresolved ? 'Stored quantity' : 'Weight'], ['Reel', unresolved ? 'Stored pack / secondary quantity' : sheet ? 'Bundles' : 'Reels'],
		...(unresolved ? unitColumns : [['ReelNo', sheet ? 'Bundle no.' : 'Reel no.'], ...paperColumns]),
		...(sheet ? sheetColumns : []), ...closingColumns,
	];
	return <div className="space-y-3">
			<TransactionHeading href={listHref} backLabel="Sales invoices" title={`Invoice ${label}`}>
				{invoice ? `${entryLabel(invoice.header.EntryType)} · ${stateLabel(invoice.header)} · Read-only` : 'Read-only saved invoice'}
			</TransactionHeading>
			{error ? <p role="alert" className="text-sm text-red-700">{error} <Button size="sm" variant="outline"
				onClick={() => { setError(''); setAttempt(value => value + 1); }}>Retry</Button></p> : !invoice ? <p role="status">Loading invoice…</p> : <>
				{unresolved && <p className="rounded border border-amber-100 bg-amber-50 p-2 text-xs text-amber-900">
					Windows stored both General and Other with the same profile code. Saved values are shown without guessing the original workflow.
				</p>}
				<>
				<TransactionFields title="Invoice details">
					{headerFields.map(([key, title]) => <div key={key} className="min-w-0">
						<p className="text-[11px] text-slate-500">{title}</p><p className="break-words text-xs font-medium">{valueLabel(key, invoice.header[key])}</p>
					</div>)}
					{([['TotReels', unresolved ? 'Stored count total' : sheet ? 'Total bundles' : 'Total reels'],
						['TotWeight', unresolved ? 'Stored quantity total' : 'Total weight']] as const).map(([key, title]) =>
						<div key={key}><p className="text-[11px] text-slate-500">{title}</p><p className="text-xs font-medium">{valueLabel(key, invoice.header[key])}</p></div>)}
					{invoice.header.Remark && <div className="col-span-full"><p className="text-[11px] text-slate-500">Remark</p>
						<p className="whitespace-pre-wrap break-words text-xs">{invoice.header.Remark}</p></div>}
				</TransactionFields>
				<section className="overflow-hidden rounded-lg border border-slate-200 bg-white">
					<h2 className="border-b border-slate-200 px-3 py-2 text-xs font-semibold text-slate-900">Items <span className="font-normal text-slate-400">({invoice.lines.length})</span></h2>
					{invoice.lines.length === 0 ? <p className="p-6 text-xs text-slate-600">No saved lines were found for this invoice.</p> :
					<GridScrollViewport className="max-h-[45vh]" label="Saved invoice lines">
						<table className="w-full text-left text-xs" aria-label="Saved invoice lines">
							<thead className="erp-listing-head"><tr>{columns.map(([key, title]) =>
								<th key={key} scope="col" className="whitespace-nowrap px-3 py-2">{title}</th>)}</tr></thead>
							<tbody>{invoice.lines.map(line => <tr key={line.V_SNo} className="border-t">{columns.map(([key]) =>
								<td key={key} className="whitespace-nowrap px-3 py-1.5">{line[key] || '—'}</td>)}</tr>)}</tbody>
						</table>
					</GridScrollViewport>}
				</section>
				</>
			</>}
			<RecordActionBar busy={false} status="Read-only" actions={[{ id: 'close', label: 'Close invoice', icon: X, onSelect: onClose }]}
				details={invoice ? [{ label: 'Prepared by', value: invoice.header.PreparedBy }, { label: 'Modified by', value: invoice.header.ModifiedBy },
					{ label: 'Approved by', value: invoice.header.ApprovedBy }] : []} />
		</div>;
}
