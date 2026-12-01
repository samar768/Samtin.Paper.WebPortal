'use client';

import { useEffect, useEffectEvent, useId, useRef, useState, type ReactNode } from 'react';
import { z } from 'zod';
import { Pencil, Plus, Printer, RefreshCw, Save, Trash2 } from 'lucide-react';
import { toast } from 'sonner';
import { Button } from '@/components/ui/button';
import { useConfirmDialog } from '@/components/confirm-dialog';
import { ErpLookup } from '@/components/erp-lookup';
import { ErpNumericInput, ErpTextInput } from '@/components/erp-input';
import { HeaderExpenseSection } from '@/components/header-expense-section';
import { LineTaxDialog } from '@/components/line-tax-dialog';
import { RecordActionBar, type RecordAction } from '@/components/record-action-bar';
import { SaveConfirmationDialog, type SaveConfirmation } from '@/components/save-confirmation-dialog';
import { TermsPanel } from '@/components/terms-panel';
import { TransactionFields, TransactionHeading } from '@/components/transaction-form';
import { TransactionTabs } from '@/components/transaction-tabs';
import { VoucherTypeField } from '@/components/voucher-type-field';
import { ApiError, api, emptySchema, errorMessage, type DataRow } from '@/lib/poc-api';
import { effectiveAllocations } from '@/lib/expense-structure';
import { InvoiceLineGrid, inputClass } from './InvoiceLineGrid';
import {
	blankLine, confirmationSchema, documentSchema, fromDocument, hasContent, lineSchema, mergeServerLine, payload, referenceSchema,
	supplementarySchema, toLine, vouchersSchema, withHeaderAccounts, type Draft, type InvoiceDocument, type InvoiceOrder, type Line, type Paper,
} from './invoice-model';
import { headerKeys as profileHeaderKeys, type ExtraHeaderField, type InvoiceProfileUi } from './invoice-profiles';

export type SalesInvoiceStatus = { label?: string; dirty: boolean; busy: boolean };

function fieldErrors(error: unknown): Record<string, string> {
	if (!(error instanceof ApiError)) return {};
	return Object.fromEntries(Object.entries(error.errors).map(([path, messages]) => [path, messages[0] ?? error.message]));
}

const signatureOf = (draft: Draft, profile: InvoiceProfileUi) => JSON.stringify(payload(draft, profileHeaderKeys(profile), profile.paperLines));

function Field({ label, required, wide, children }: { label: string; required?: boolean; wide?: boolean; children: ReactNode }) {
	return <div className={`min-w-0 space-y-1 text-[11px] text-slate-500${wide ? ' col-span-2' : ''}`}>
		<span>{label}{required && <span className="text-red-500"> *</span>}</span>{children}
	</div>;
}

/**
 * Sales Invoice entry for the Windows Other, Reel and Sheet forms. The shared header, numbering, orders, expense structure, terms,
 * confirmations and commands live here; the profile supplies its extra header fields, grid columns and labels.
 */
export default function SalesInvoiceForm({ profile, id, contextVersion, listHref, active, onStatus, onSaved, onDeleted, onNew }: {
	profile: InvoiceProfileUi; id?: string; contextVersion: string; listHref: string; active: boolean;
	onStatus: (status: SalesInvoiceStatus) => void; onSaved: (id: string) => void; onDeleted: () => void; onNew: () => void;
}) {
	const formId = useId();
	const base = `/invoices/${profile.id}`;
	const name = `Sales Invoice (${profile.title})`;
	const keys = profileHeaderKeys(profile);
	const toPayload = (draft: Draft) => payload(draft, keys, profile.paperLines);
	const { confirm, dialog } = useConfirmDialog();
	const [invoice, setInvoice] = useState<InvoiceDocument | null>(null);
	const [draft, setDraft] = useState<Draft | null>(null);
	const [baseline, setBaseline] = useState('');
	const [loadError, setLoadError] = useState('');
	const [attempt, setAttempt] = useState(0);
	const [vouchers, setVouchers] = useState<z.infer<typeof vouchersSchema> | null>(null);
	const [orders, setOrders] = useState<InvoiceOrder[]>([]);
	const [ticked, setTicked] = useState<string[]>([]);
	const [busy, setBusy] = useState(false);
	const [error, setError] = useState('');
	const [errors, setErrors] = useState<Record<string, string>>({});
	const [manualReference, setManualReference] = useState(false);
	const [calculating, setCalculating] = useState(false);
	const [taxKey, setTaxKey] = useState<string | null>(null);
	const [pendingConfirmations, setPendingConfirmations] = useState<SaveConfirmation[] | null>(null);
	const requestKey = useRef<string | null>(null);
	const calculated = useRef('');
	const headers = { 'X-ERP-Context': contextVersion };

	function load(invoice: InvoiceDocument) {
		const next = fromDocument(invoice);
		const signature = signatureOf(next, profile);
		setInvoice(invoice); setDraft(next); setBaseline(signature);
		calculated.current = signature;
		setErrors({}); setError(''); setManualReference(false); requestKey.current = null;
	}
	const loaded = useEffectEvent(load);

	useEffect(() => {
		const controller = new AbortController();
		const path = id ? `${base}/document?${new URLSearchParams({ id })}` : `${base}/new`;
		api(path, documentSchema, { headers: { 'X-ERP-Context': contextVersion }, signal: controller.signal })
			.then(value => { if (!controller.signal.aborted) { loaded(value); setLoadError(''); } })
			.catch((failure: unknown) => { if (!controller.signal.aborted) setLoadError(errorMessage(failure)); });
		if (!id) api(`${base}/voucher-types`, vouchersSchema, { headers: { 'X-ERP-Context': contextVersion }, signal: controller.signal })
			.then(value => { if (!controller.signal.aborted) setVouchers(value); })
			.catch(() => { if (!controller.signal.aborted) setVouchers([]); });
		return () => controller.abort();
	}, [attempt, base, contextVersion, id]);

	const signature = draft ? JSON.stringify(toPayload(draft)) : '';
	const dirty = Boolean(draft) && signature !== baseline;
	const label = id ? `Invoice ${invoice?.header.RecId ?? ''}`.trim() : undefined;
	useEffect(() => { onStatus({ label, dirty, busy }); }, [busy, dirty, label, onStatus]);

	const writable = Boolean(invoice && !invoice.lockReason && (id ? invoice.capabilities.edit : true));
	const disabled = !writable || busy;
	const voucher = draft?.header.V_Type ?? null;

	// Server-side recalculation (FCalculate / CalOtherAddDed / credit) after each settled change.
	useEffect(() => {
		if (!draft || !voucher || !writable || signature === calculated.current) return;
		const controller = new AbortController();
		const timer = setTimeout(() => {
			setCalculating(true);
			api(`${base}/calculate${id ? `?${new URLSearchParams({ id })}` : ''}`, documentSchema, {
				method: 'POST', headers, signal: controller.signal, body: JSON.stringify({ ...toPayload(draft), version: invoice?.version }),
			}).then(result => {
				if (controller.signal.aborted) return;
				calculated.current = signature;
				setInvoice(current => current ? { ...current, totals: result.totals, credit: result.credit, confirmations: result.confirmations,
					numbers: id ? current.numbers : { ...result.numbers, reference: current.numbers.reference } } : current);
				setDraft(current => {
					if (!current || JSON.stringify(toPayload(current)) !== signature) return current;
					let index = 0;
					const lines = current.lines.map(line => {
						if (!hasContent(line)) return line;
						const server = result.lines[index++];
						return server ? mergeServerLine(line, server, profile.locksPickedRow) : line;
					});
					const next = { ...current, lines, headerExpenses: result.headerExpenses };
					calculated.current = JSON.stringify(toPayload(next));
					return next;
				});
				setErrors({});
			}).catch((failure: unknown) => {
				if (controller.signal.aborted) return;
				calculated.current = signature;
				setErrors(fieldErrors(failure));
			}).finally(() => { if (!controller.signal.aborted) setCalculating(false); });
		}, 400);
		return () => { clearTimeout(timer); controller.abort(); };
	// eslint-disable-next-line react-hooks/exhaustive-deps
	}, [signature, voucher, writable, id]);

	if (loadError) return <p role="alert" className="text-sm text-red-700">{loadError} <Button size="sm" variant="outline"
		onClick={() => { setLoadError(''); setAttempt(value => value + 1); }}>Retry</Button></p>;
	if (!invoice || !draft) return <p role="status" className="text-sm">Loading {name}…</p>;

	const header = draft.header;
	const editing = Boolean(id);
	const orderBased = ticked.length > 0 || profile.pendingOrders && draft.lines.some(line => line.ordDocId);
	const formScope = (() => {
		const location = header.FormLocation?.trim().toUpperCase();
		return location === 'CENTRAL' || location === 'OUT OF COUNTRY' ? location : 'LOCAL';
	})();
	const editFormLocation = editing ? ({ O: 'CENTRAL', C: 'OUT OF COUNTRY', W: 'LOCAL' } as Record<string, string>)[header.PartyLocation?.trim().toUpperCase() ?? ''] : undefined;
	const taxLine = draft.lines.find(line => line.key === taxKey);
	const numbers = invoice.numbers;

	function change(update: (draft: Draft) => Draft) { setDraft(current => current ? update(current) : current); }
	function setHeader(values: DataRow) { change(current => ({ ...current, header: { ...current.header, ...values } })); }
	function setLine(key: string, values: Partial<Line>) {
		change(current => ({ ...current, lines: current.lines.map(line => line.key === key ? { ...line, ...values } : line) }));
	}
	function setPaper(key: string, values: Partial<Paper>) {
		change(current => ({ ...current, lines: current.lines.map(line => line.key === key ? { ...line, paper: { ...line.paper, ...values } } : line) }));
	}

	async function reference(kind: string, key: string | null) {
		if (!key) return null;
		try {
			return await api(`${base}/reference?${new URLSearchParams({ kind, key, ...(id ? { id } : {}), ...(header.V_Date ? { date: header.V_Date } : {}) })}`,
				referenceSchema, { headers });
		} catch (failure) { setError(errorMessage(failure)); return null; }
	}

	async function selectVoucher(code: string) {
		if (!code || code === voucher) return;
		if ((draft!.lines.some(line => line.itemCode) || ticked.length) && !await confirm({
			title: 'Change invoice type?', message: 'Changing the type clears the against form, item rows, orders, tax structure and terms.',
			confirmLabel: 'Change type',
		})) return;
		setBusy(true);
		try {
			const fresh = await api(`${base}/new?${new URLSearchParams({ voucher: code })}`, documentSchema, { headers });
			setTicked([]);
			setInvoice(current => current ? { ...current, numbers: fresh.numbers, notices: fresh.notices } : current);
			change(current => ({
				...current, lines: [], headerExpenses: fresh.headerExpenses, terms: fresh.terms, headerAccounts: undefined,
				header: { ...current.header, V_Type: code, VoucherName: fresh.header.VoucherName ?? code, FormCode: null, FormLocation: null,
					RefOrdDocId: null, RecId: manualReference ? current.header.RecId : fresh.header.RecId, SerialNo: fresh.header.SerialNo,
					BookNo: fresh.header.BookNo },
			}));
		} catch (failure) { setError(errorMessage(failure)); } finally { setBusy(false); }
	}

	// Windows Refresh reloads the header heads from the voucher configuration.
	async function refreshStructure() {
		if (!voucher) return;
		setBusy(true);
		try {
			const fresh = await api(`${base}/new?${new URLSearchParams({ voucher })}`, documentSchema, { headers });
			change(current => ({ ...current, headerExpenses: fresh.headerExpenses, headerAccounts: undefined,
				templateHeader: editing ? true : current.templateHeader }));
		} catch (failure) { setError(errorMessage(failure)); } finally { setBusy(false); }
	}

	async function selectParty(code: string | null) {
		setTicked([]); setOrders([]);
		change(current => ({ ...current, header: { ...current.header, PartyCode: code, PartyAddress: null, RefInvNo: null },
			lines: profile.pendingOrders ? current.lines.filter(line => !line.ordDocId) : current.lines }));
		const result = await reference('party', code);
		if (!result) return;
		change(current => ({ ...current, header: { ...current.header, PartyLocation: result.header.PartyLocation ?? null,
			Through: current.header.Through?.trim() ? current.header.Through : result.header.Through ?? null,
			PolicyNo: current.header.PolicyNo?.trim() ? current.header.PolicyNo : result.header.PolicyNo ?? null } }));
		if (result.credit) setInvoice(current => current ? { ...current, credit: result.credit } : current);
		setOrders(result.orders ?? []);
	}

	async function selectForm(code: string | null) {
		const result = await reference('form', code);
		change(current => ({
			...current,
			header: { ...current.header, FormCode: code, FormLocation: result?.header.FormLocation ?? null,
				...(editing ? {} : { PartyCode: null, PartyAddress: null }) },
			headerExpenses: current.headerExpenses.map(row => row.ExpShortCode?.trim().toUpperCase() === 'TAX' && result
				? { ...row, Per: result.header.TaxPer ?? row.Per } : row),
		}));
		if (!editing) { setOrders([]); setTicked([]); }
	}

	async function toggleOrder(order: string) {
		const next = ticked.includes(order) ? ticked.filter(value => value !== order) : [...ticked, order];
		if (draft!.lines.some(line => line.itemCode && !line.ordDocId) && next.length && !await confirm({
			title: 'Fill items from orders?', message: 'Selected orders replace the item rows entered manually.', confirmLabel: 'Use orders',
		})) return;
		setBusy(true);
		try {
			const lines = await api(`${base}/order-lines`, z.array(lineSchema), {
				method: 'POST', headers, body: JSON.stringify({ voucherType: voucher, orders: next }) });
			setTicked(next);
			change(current => ({ ...current, lines: lines.map(toLine) }));
		} catch (failure) { setError(errorMessage(failure)); } finally { setBusy(false); }
	}

	async function selectReferenceInvoice(code: string | null) {
		setHeader({ RefInvNo: code });
		if (!code) return;
		setBusy(true);
		try {
			const source = await api(`${base}/supplementary?${new URLSearchParams({ reference: code })}`, supplementarySchema, { headers });
			change(current => ({ ...current, header: { ...current.header, ...source.header },
				lines: source.lines.map(toLine), headerExpenses: source.headerExpenses, headerAccounts: undefined }));
		} catch (failure) { setError(errorMessage(failure)); } finally { setBusy(false); }
	}

	async function submit(confirmations: string[] = []) {
		if (!draft) return;
		setBusy(true); setError(''); setErrors({});
		requestKey.current ??= crypto.randomUUID();
		try {
			const saved = await api(`${base}${id ? `?${new URLSearchParams({ id })}` : ''}`, documentSchema, {
				method: id ? 'PUT' : 'POST', headers,
				body: JSON.stringify({ ...toPayload(draft), idempotencyKey: requestKey.current, version: invoice?.version,
					automaticReference: !id && !manualReference && invoice!.numbers.referenceConfigured, confirmations }),
			});
			toast.success(id ? 'Invoice saved and reposted' : `Invoice ${saved.header.RecId} saved`);
			setPendingConfirmations(null);
			if (id) load(saved); else onSaved(saved.id!);
		} catch (failure) {
			const pending = failure instanceof ApiError && failure.code === 'confirmation_required'
				? z.object({ confirmations: z.array(confirmationSchema) }).safeParse(failure.body) : null;
			requestKey.current = pending?.success || failure instanceof ApiError && failure.status !== 409 ? null : requestKey.current;
			if (pending?.success) setPendingConfirmations([...pending.data.confirmations,
				...(pendingConfirmations ?? []).filter(item => confirmations.includes(item.code))]);
			else { setPendingConfirmations(null); setError(errorMessage(failure)); setErrors(fieldErrors(failure)); }
		} finally { setBusy(false); }
	}

	async function remove() {
		if (!id || !invoice?.version || !await confirm({
			title: 'Delete this invoice?', confirmLabel: 'Delete invoice', tone: 'danger',
			message: 'The invoice, its stock issue, tax form entry, terms, tax structure and ledger posting are removed together.',
		})) return;
		setBusy(true);
		try {
			await api(`${base}?${new URLSearchParams({ id, version: invoice.version })}`, emptySchema, { method: 'DELETE', headers });
			toast.success('Invoice deleted');
			onDeleted();
		} catch (failure) { setError(errorMessage(failure)); } finally { setBusy(false); }
	}

	const lookup = (key: string, lookupId: string, title: string, options: {
		required?: boolean; filters?: Record<string, string | null | undefined>; locked?: boolean; onSelect?: (code: string | null) => void;
		fallback?: string | null; wide?: boolean;
	} = {}) => <Field key={key} label={title} required={options.required} wide={options.wide}>
		<ErpLookup id={`${formId}-${key}`} lookupId={lookupId} label={title} value={header[key] ?? null} required={Boolean(options.required)}
			disabled={disabled || Boolean(options.locked)} filters={options.filters} fallbackLabel={options.fallback}
			validationError={errors[`header.${key}`]} validationPath={`header.${key}`}
			onChange={code => options.onSelect ? options.onSelect(code) : setHeader({ [key]: code })} />
	</Field>;
	const fieldError = (key: string) => errors[`header.${key}`] && <span className="text-[10px] text-red-700">{errors[`header.${key}`]}</span>;
	const text = (key: string, title: string, options: { required?: boolean; maxLength?: number; locked?: boolean; wide?: boolean } = {}) =>
		<Field key={key} label={title} required={options.required} wide={options.wide}>
			<ErpTextInput id={`${formId}-${key}`} className={inputClass} value={header[key] ?? ''} maxLength={options.maxLength}
				disabled={disabled || Boolean(options.locked)} aria-invalid={Boolean(errors[`header.${key}`])} data-validation-path={`header.${key}`}
				onValueChange={value => { if (key === 'RecId' && !editing) setManualReference(Boolean(value.trim())); setHeader({ [key]: value }); }} />
			{fieldError(key)}
		</Field>;
	const date = (key: string, title: string, options: { required?: boolean; locked?: boolean } = {}) =>
		<Field key={key} label={title} required={options.required}>
			<input type="date" className={`${inputClass} w-full border px-2 disabled:bg-slate-50`} value={header[key] ?? ''}
				disabled={disabled || Boolean(options.locked)} aria-label={title} aria-invalid={Boolean(errors[`header.${key}`])}
				onChange={event => setHeader({ [key]: event.currentTarget.value || null })} />
			{fieldError(key)}
		</Field>;
	const lineOrders = [...new Map(draft.lines.filter(line => line.ordDocId).map(line => [line.ordDocId!, line.orderNo ?? line.ordDocId!])).entries()];
	// Profile header fields: Item Type (Reel), Ref. Order from the rows' orders (FHP_RefOrder) and Kanta weight.
	const extra = (section: ExtraHeaderField['section']) => profile.extraHeader.filter(field => field.section === section).map(field =>
		field.kind === 'lookup' ? lookup(field.key, field.lookupId!, field.title, { required: field.required,
			locked: field.lockedOnEdit && editing, fallback: field.labels?.[header[field.key] ?? ''] })
		: field.kind === 'number' ? <Field key={field.key} label={field.title}>
			<ErpNumericInput decimal id={`${formId}-${field.key}`} className={inputClass} value={header[field.key] ?? ''} disabled={disabled}
				aria-label={field.title} aria-invalid={Boolean(errors[`header.${field.key}`])} data-validation-path={`header.${field.key}`}
				onValueChange={value => setHeader({ [field.key]: value })} />
			{fieldError(field.key)}
		</Field>
		: <Field key={field.key} label={field.title}>
			<select className={`${inputClass} w-full border px-2 disabled:bg-slate-50`} aria-label={field.title} value={header[field.key] ?? ''}
				disabled={disabled || !lineOrders.length} onChange={event => setHeader({ [field.key]: event.currentTarget.value || null,
					RefOrderNo: lineOrders.find(([order]) => order === event.currentTarget.value)?.[1] ?? null })}>
				<option value="">{lineOrders.length ? 'None' : header.RefOrderNo ?? 'No order rows'}</option>
				{lineOrders.map(([order, orderNo]) => <option key={order} value={order}>{orderNo}</option>)}
			</select>
			{fieldError(field.key)}
		</Field>);

	const credit = invoice.credit;
	const totals = <dl className="flex flex-wrap items-center gap-x-8 gap-y-2 text-xs">
		{([[profile.countLabel(header), invoice.totals.count], [profile.quantityLabel, invoice.totals.quantity], ['Amount', invoice.totals.amount],
			['Doc. Dr. Amt.', invoice.totals.netAmount], ['Balance', credit?.balance], ['Limit', credit?.limit],
			['Cr. Limit Bal.', credit?.available]] as const).map(([title, value]) => <div key={title} className="flex items-baseline gap-2">
			<dt className="text-slate-500">{title}</dt><dd className={`font-semibold tabular-nums ${title === 'Cr. Limit Bal.' && Number(value) < 0 ? 'text-red-700' : 'text-slate-900'}`}>{value ?? '—'}</dd>
		</div>)}
	</dl>;
	const general = <>
		<TransactionFields title="Invoice details">
			<VoucherTypeField value={voucher ?? ''} options={editing ? [{ code: voucher ?? '', label: header.VoucherName ?? voucher ?? '' }] : vouchers}
				disabled={disabled || editing || !vouchers?.length} showCode={false} onChange={value => void selectVoucher(value)} />
			{text('RecId', 'Invoice No.', { required: true, maxLength: 10 })}
			{date('V_Date', 'Invoice Date', { required: true, locked: editing && !invoice.capabilities.changeDate })}
			{numbers.bookNumbersShown && <>
				{text('SerialNo', 'Serial No.', { maxLength: 8 })}
				<Field label="Book No."><p className="h-8 rounded border border-slate-100 bg-slate-50 px-2 py-1.5 text-xs">{header.BookNo ?? '—'}</p></Field>
			</>}
			{lookup('FormCode', 'sio-forms', 'Against Form', { required: true, onSelect: code => void selectForm(code),
				filters: { voucher, location: editFormLocation } })}
			{lookup('PartyCode', 'sio-buyers', 'Party', { required: true, locked: editing, wide: true, fallback: header.PartyName,
				filters: { 'form-scope': formScope }, onSelect: code => void selectParty(code) })}
			{lookup('PartyAddress', 'sio-addresses', 'Party Address', { locked: !header.PartyCode, filters: { party: header.PartyCode } })}
			{lookup('SupplimentYN', 'sio-yes-no', 'Supplementary', { required: true, locked: editing,
				onSelect: code => setHeader({ SupplimentYN: code, ...(code === 'Y' ? {} : { RefInvNo: null }) }) })}
			{lookup('RefInvNo', 'sio-ref-invoices', 'Ref. Invoice No.', { required: header.SupplimentYN === 'Y',
				locked: editing || header.SupplimentYN !== 'Y' || !header.PartyCode || !voucher,
				filters: { party: header.PartyCode, voucher, 'sale-type': profile.referenceSaleType }, onSelect: code => void selectReferenceInvoice(code) })}
			{extra('details')}
			{text('Form31No', 'Form 31 No.', { maxLength: 20 })}
			{lookup('Excise', 'sio-excise', 'Excise', { required: true })}
			{lookup('PolicyNo', 'sio-policies', 'Policy No.', { wide: true,
				onSelect: code => { setHeader({ PolicyNo: code }); void reference('policy', code).then(result => {
					if (result) setHeader({ Policy_Per: result.header.Policy_Per ?? null }); }); } })}
		</TransactionFields>
		<TransactionFields title="Dispatch">
			{lookup('Transporter', 'sio-transporters', 'Transporter', { required: true, wide: true })}
			{lookup('GIDocId', 'sio-gates', 'Gate No.', { locked: editing, onSelect: code => {
				setHeader({ GIDocId: code });
				void reference('gate', code).then(result => { if (result) setHeader({ Transporter: result.header.Transporter ?? null, VehicleNo: result.header.VehicleNo ?? null }); });
			} })}
			{text('VehicleNo', 'Vehicle No.', { required: true, maxLength: 15 })}
			{lookup('FromPlace', 'sio-cities', 'From', { required: true })}
			{lookup('ToPlace', 'sio-cities', 'To', { required: true })}
			{lookup('Godown', 'sio-godowns', 'Godown', { required: true })}
			{extra('dispatch')}
			{lookup('Consignee', 'sio-consignees', 'Consignee', { wide: true })}
			{lookup('DeliveryAt', 'sio-delivery', 'Delivery At', { wide: true, onSelect: code => {
				setHeader({ DeliveryAt: code });
				void reference('delivery', code).then(result => { if (result?.header.ToPlace) setHeader({ ToPlace: result.header.ToPlace }); });
			} })}
			{text('Through', 'Through', { maxLength: 50 })}
			{text('GRNo', 'GR No.', { maxLength: 15 })}
			{date('GRDate', 'GR Date')}
			{date('PrepDate', 'Preparation Date')}
			{text('PrepTime', 'Preparation Time', { maxLength: 10 })}
			{date('RemDate', 'Removal Date')}
			{text('RemTime', 'Removal Time', { maxLength: 10 })}
			{text('Remark', 'Remark', { wide: true, maxLength: 4000 })}
		</TransactionFields>
		{profile.pendingOrders && !editing && header.PartyCode && orders.length > 0 && <section className="rounded-lg border border-slate-200 bg-white p-3 space-y-2">
			<h2 className="text-xs font-semibold text-slate-900">Pending orders <span className="font-normal text-slate-400">({orders.length})</span></h2>
			<p className="text-[11px] text-slate-500">Tick orders to fill the items with their open balances. Items then come only from the ticked orders.</p>
			<div className="flex flex-wrap gap-2">{orders.map(order => <label key={order.docId}
				className="flex items-center gap-2 rounded border border-slate-200 px-2 py-1 text-xs">
				<input type="checkbox" checked={ticked.includes(order.docId)} disabled={disabled || !voucher}
					onChange={() => void toggleOrder(order.docId)} />{order.orderNo}<span className="text-slate-400">{order.date}</span>
			</label>)}</div>
		</section>}
		<InvoiceLineGrid title="Items" hint={profile.hint(header)} columns={profile.columns(header)} minWidth={profile.minWidth(header)}
			lines={draft.lines} writable={writable} busy={busy} canAdd={!orderBased && Boolean(voucher)} totals={totals}
			emptyMessage={voucher ? profile.pendingOrders ? 'No items yet. Add a line or tick pending orders.' : 'No items yet. Add a line.'
				: 'Select the invoice type to enter items.'}
			context={{ formId, disabled, errors, header, capabilities: invoice.capabilities, orderBased }}
			onAdd={() => change(current => ({ ...current, lines: [...current.lines, blankLine()] }))}
			onRemove={key => change(current => ({ ...current, lines: current.lines.filter(line => line.key !== key) }))}
			onTax={setTaxKey} onLine={setLine} onPaper={setPaper} />
		<HeaderExpenseSection rows={draft.headerExpenses} disabled={disabled} errors={errors}
			allocations={effectiveAllocations(draft.headerExpenses, draft.templateHeader ? [] : invoice.headerAllocations, draft.headerAccounts ?? [])}
			onRefresh={voucher && writable ? () => void refreshStructure() : undefined}
			accounts={{ lookupId: 'sio-accounts', onApply: selections => change(current => withHeaderAccounts(current, selections)) }}
			emptyMessage="Select the invoice type to load its tax structure."
			onChange={rows => change(current => ({ ...current, headerExpenses: rows }))} />
	</>;

	const actions: RecordAction[] = [
		...(editing && writable ? [{ id: 'edit', label: 'Edit invoice', icon: Pencil, group: 'document', onSelect: () =>
			window.document.getElementById(`${formId}-RecId`)?.focus() }] : []),
		...(writable ? [{ id: 'calculate', label: 'Recalculate', icon: RefreshCw, group: 'document', disabled: !voucher,
			onSelect: () => { calculated.current = ''; change(current => ({ ...current })); } }] : []),
		{ id: 'new', label: `New ${profile.title} invoice`, icon: Plus, group: 'document', onSelect: onNew },
		{ id: 'print', label: 'Print invoice', icon: Printer, group: 'document', disabled: true,
			reason: `The Windows ${profile.title} invoice print layout has not been migrated yet.`, onSelect: () => undefined },
		...(editing && invoice.capabilities.delete ? [{ id: 'delete', label: 'Delete invoice', icon: Trash2, group: 'danger', destructive: true,
			disabled: busy || dirty, reason: dirty ? 'Save or discard changes first.' : undefined, onSelect: () => void remove() }] : []),
	];
	return <div className="space-y-3">
		{dialog}
		<TransactionHeading href={listHref} backLabel="Sales invoices" title={editing ? `Invoice ${invoice.header.RecId ?? ''}` : `New ${name}`}>
			{dirty ? 'Unsaved changes' : editing ? 'Saved record' : 'New invoice'} · {header.VoucherName ?? voucher ?? 'Select type'}
		</TransactionHeading>
		{error && <p role="alert" className="rounded border border-red-200 bg-red-50 p-3 text-xs text-red-700">{error}</p>}
		{invoice.lockReason && <p className="rounded border border-amber-200 bg-amber-50 p-2 text-xs text-amber-800">{invoice.lockReason}</p>}
		{invoice.notices.map(notice => <p key={notice} role="status" className="rounded border border-amber-200 bg-amber-50 p-2 text-xs text-amber-800">{notice}</p>)}
		<p role="status" className="text-xs text-slate-500">
			Voucher number: <strong>{numbers.voucherNumber ?? '—'}</strong>{' · '}{numbers.final ? 'Final' : 'Provisional - allocated on Save'}
			{!editing && voucher && <span>{' · '}{manualReference || !numbers.referenceConfigured ? 'Manual invoice number' : 'Automatic invoice number'}</span>}
			{calculating && <span>{' · '}Updating amounts…</span>}
		</p>
		<TransactionTabs label={`${profile.title} invoice sections`} tabs={[
			{ label: 'General', content: general },
			{ label: 'Terms and Conditions', content: <TermsPanel terms={draft.terms} disabled={disabled} errors={errors}
				emptyMessage={voucher ? 'No terms are configured for this type.' : 'Select the invoice type to load its terms.'}
				onChange={terms => change(current => ({ ...current, terms }))} /> },
			{ label: 'E-Invoice', content: <TransactionFields title="E-Invoice" compact>
				<Field label="IRN"><p className="break-all text-xs font-medium text-slate-900">{invoice.eInvoice?.irn || 'Not registered'}</p></Field>
				<Field label="Status"><p className="text-xs font-medium text-slate-900">{invoice.eInvoice?.cancelled ? 'Cancelled' : invoice.eInvoice?.irn ? 'Registered' : 'Not registered'}</p></Field>
				<p className="col-span-full text-[11px] text-slate-500">E-invoice registration, cancellation and QR are done from the Windows ERP. A cancelled e-invoice locks the bill.</p>
			</TransactionFields> },
		]} />
		<RecordActionBar busy={busy} status={busy ? 'Working...' : dirty ? 'Unsaved changes' : editing ? 'Saved record' : 'New draft'}
			actions={actions} primary={writable ? { id: 'save', label: 'Save invoice', icon: Save, disabled: busy || !dirty || !voucher, onSelect: () => void submit() } : undefined}
			details={[{ label: 'Created by', value: invoice.recordInfo?.createdBy }, { label: 'Modified by', value: invoice.recordInfo?.modifiedBy },
				{ label: 'Approved by', value: invoice.recordInfo?.approvedBy }, { label: 'Entered on', value: invoice.recordInfo?.enteredOn }]} />
		<LineTaxDialog open={active && taxLine !== undefined} rowNumber={draft.lines.findIndex(line => line.key === taxKey) + 1}
			itemName={taxLine?.itemName} rows={taxLine?.expenses ?? []} disabled={disabled} onClose={() => setTaxKey(null)}
			onChange={rows => { if (taxLine) setLine(taxLine.key, { expenses: rows }); }} />
		<SaveConfirmationDialog open={active && pendingConfirmations !== null} items={pendingConfirmations} busy={busy}
			description="The Windows ERP asks the following before saving this invoice."
			onCancel={() => setPendingConfirmations(null)} onConfirm={codes => void submit(codes)} />
	</div>;
}
