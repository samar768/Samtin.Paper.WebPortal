'use client';

import { useEffect, useId, useRef, useState } from 'react';
import { ArrowLeft, ArrowRight, Check, Pencil, Save, X } from 'lucide-react';
import { toast } from 'sonner';
import { ApiError, api, errorMessage, type DataRow } from '@/lib/poc-api';
import { masterFormSchema, masterRecordSchema, type ItemVendor, type ItemSpecification, type MasterForm, type MasterRecord } from '@/lib/erp-masters';
import { ItemVendors, ItemSpecifications, ItemStockSummary, type GridRow } from '@/components/erp-item-details';
import { masterSavePayload } from '@/lib/master-draft';
import { itemNumericFormat, itemQuickFields, itemSectionFor, itemSections, missingItemField } from '@/lib/item-master-layout';
import { ErpDrawer } from '@/components/erp-drawer';
import { ErpField } from '@/components/order-field';
import { RecordActionBar } from '@/components/record-action-bar';
import { useSession } from '@/components/poc-session';
import { Button } from '@/components/ui/button';
import { useConfirmDialog } from '@/components/confirm-dialog';

const itemTabs = [{ id: 'overview', label: 'Overview' }, ...itemSections, { id: 'vendors', label: 'Approved Vendors' },
	{ id: 'specifications', label: 'Specifications' }, { id: 'stock', label: 'Stock Summary' }] as const;
type ItemTab = (typeof itemTabs)[number]['id'];
const detailsPayload = <T,>(rows: GridRow<T>[]) => rows.map(({ rowId, ...row }) => { void rowId; return row; });

export function ErpMasterDrawer({ masterId, recordId, mode, onClose, onSaved, onCloseAutoFocus, fromLookup = false, fromLookupId, fieldValueHelp,
	fullItem: fullWorkspace = false, onContinueItem, onEditItem }: {
	masterId: string; recordId?: string; mode: 'new' | 'view' | 'edit'; onClose: () => void;
	onSaved: (record: MasterRecord) => Promise<void> | void; onCloseAutoFocus?: (event: Event) => void;
	fromLookup?: boolean; fromLookupId?: string;
	/** Narrows a field's value help to records the source lookup lists (from the lookup's create binding). */
	fieldValueHelp?: Record<string, string>;
	fullItem?: boolean; onContinueItem?: () => void; onEditItem?: () => void;
}) {
	const session = useSession();
	const [form, setForm] = useState<MasterForm | null>(null);
	const [values, setValues] = useState<DataRow>({});
	const [error, setError] = useState('');
	const [busy, setBusy] = useState(false);
	const [attempt, setAttempt] = useState(0);
	const [saved, setSaved] = useState<MasterRecord | null>(null);
	const [uncertain, setUncertain] = useState(false);
	const [tab, setTab] = useState<ItemTab>(mode === 'view' ? 'overview' : 'details');
	const [invalidField, setInvalidField] = useState<string | null>(null);
	const [vendors, setVendors] = useState<GridRow<ItemVendor>[]>([]);
	const [specifications, setSpecifications] = useState<GridRow<ItemSpecification>[]>([]);
	const id = useId();
	const itemMaster = masterId === 'item-master';
	// An item created from a transaction item help: the server checks it against that help's item types.
	const salesItemLookup = itemMaster && Boolean(fromLookupId);
	const [lookupExpanded, setLookupExpanded] = useState(false);
	const fullItem = fullWorkspace || lookupExpanded;
	const command = useRef<string | null>(null);
	const pending = useRef<string | null>(null);
	const formRef = useRef<HTMLFormElement | null>(null);
	const headingRef = useRef<HTMLHeadingElement | null>(null);
	const continuing = useRef(false);
	const { confirm, dialog } = useConfirmDialog();
	const vendorsChanged = JSON.stringify(detailsPayload(vendors)) !== JSON.stringify(form?.itemDetails?.vendors ?? []);
	const specificationsChanged = JSON.stringify(detailsPayload(specifications)) !== JSON.stringify(form?.itemDetails?.specifications ?? []);
	const dirty = !saved && Boolean(form && (vendorsChanged || specificationsChanged ||
		JSON.stringify(values) !== JSON.stringify(form.record?.values ?? form.definition.defaults)));
	const visibleTabs = itemTabs.filter(entry => entry.id === 'stock' ? form?.itemDetails?.canViewStock :
		(entry.id !== 'vendors' && entry.id !== 'specifications') || form?.itemDetails);
	const editable = Boolean(form && mode !== 'view' && (mode === 'new' ? form.definition.capabilities.add : form.definition.capabilities.edit));
	const detailsDisabled = !editable || busy || Boolean(saved) || uncertain;
	useEffect(() => {
		const controller = new AbortController();
		api(`/masters/${encodeURIComponent(masterId)}/form${recordId ? `?recordId=${encodeURIComponent(recordId)}` : ''}`,
			masterFormSchema, { signal: controller.signal, headers: { 'X-ERP-Context': session.contextVersion } })
			.then(data => {
				if (controller.signal.aborted) return;
				setForm(data); setValues(data.record?.values ?? data.definition.defaults); setError('');
				setVendors((data.itemDetails?.vendors ?? []).map(row => ({ ...row, rowId: crypto.randomUUID() })));
				setSpecifications((data.itemDetails?.specifications ?? []).map(row => ({ ...row, rowId: crypto.randomUUID() })));
			}).catch((failure: unknown) => { if (!controller.signal.aborted) setError(errorMessage(failure)); });
		return () => controller.abort();
	}, [masterId, recordId, session.contextVersion, attempt]);
	useEffect(() => {
		if (!form || mode === 'view' || fullItem) return;
		const frame = requestAnimationFrame(() => formRef.current?.querySelector<HTMLElement>('input:not(:disabled), select:not(:disabled)')?.focus());
		return () => cancelAnimationFrame(frame);
	}, [form, mode, fullItem]);
	useEffect(() => {
		if (fullItem) headingRef.current?.focus();
	}, [fullItem]);
	useEffect(() => {
		const unload = (event: BeforeUnloadEvent) => { if (dirty || uncertain) event.preventDefault(); };
		const navigation = (event: Event) => {
			if ((dirty || uncertain) && !window.confirm(uncertain
				? 'The master save result is uncertain. Check the master list before creating another record. Leave this form?'
				: 'Discard unsaved master changes?')) event.preventDefault();
		};
		window.addEventListener('beforeunload', unload);
		window.addEventListener('poc:before-navigation', navigation);
		return () => { window.removeEventListener('beforeunload', unload); window.removeEventListener('poc:before-navigation', navigation); };
	}, [dirty, uncertain]);
	async function close() {
		if (busy) return;
		if ((dirty || uncertain) && !await confirm({
			tone: 'danger', title: uncertain ? 'Save result uncertain' : 'Discard unsaved changes?',
			confirmLabel: uncertain ? 'Close form' : 'Discard',
			message: uncertain
				? 'The master save result is uncertain. Check the master list before creating another record. Close this form?'
				: 'Discard unsaved master changes?',
		})) return;
		onClose();
	}
	async function save() {
		if (!form || !editable || busy) return;
		if (itemMaster && !uncertain && !saved) {
			const missing = missingItemField(form.definition.fields, values, form.record?.values);
			if (missing) {
				setInvalidField(missing.key);
				const section = itemSectionFor(missing.key);
				if (fullItem && section) setTab(section);
				setError(`${missing.label} is required.`);
				requestAnimationFrame(() => formRef.current?.querySelector<HTMLElement>('[aria-invalid="true"]')?.focus());
				return;
			}
			for (const [section, label, rows] of [
				['vendors', 'vendor', vendors], ['specifications', 'specification', specifications],
			] as const) {
				if (!(section === 'vendors' ? vendorsChanged : specificationsChanged)) continue;
				if (rows.some(row => !row.code) || new Set(rows.map(row => row.code.toUpperCase())).size !== rows.length) {
					setTab(section); setError(`Choose a ${label} on each row. Duplicate selections are not allowed.`);
					return;
				}
			}
		}
		setBusy(true); setError('');
		let persisted = saved;
		try {
			if (!persisted) {
				command.current ??= crypto.randomUUID();
				const payload = {
					...masterSavePayload(form, values, command.current),
					...(salesItemLookup ? { fromLookupId } : {}),
					...(vendorsChanged || specificationsChanged ? { itemDetails: {
						...(vendorsChanged ? { vendors: detailsPayload(vendors) } : {}),
						...(specificationsChanged ? { specifications: detailsPayload(specifications) } : {}),
					} } : {}),
				};
				const signature = JSON.stringify(payload);
				if (pending.current && pending.current !== signature)
					throw new Error('The previous master save has an uncertain result. Retry the unchanged request before editing its values.');
				pending.current = signature;
				persisted = await api(`/masters/${encodeURIComponent(masterId)}/records${recordId ? `/${encodeURIComponent(recordId)}` : ''}`,
					masterRecordSchema, { method: recordId ? 'PUT' : 'POST',
						headers: { 'X-ERP-Context': session.contextVersion }, body: JSON.stringify(payload) });
				pending.current = null; setUncertain(false); setSaved(persisted); setValues(persisted.values);
				toast.success(`Master ${persisted.id} saved`);
			}
			await onSaved(persisted);
			if (!itemMaster || fromLookup) onClose();
		} catch (failure: unknown) {
			if (persisted) setError(`Master ${persisted.id} was saved, but the calling screen could not apply it. ${errorMessage(failure)} Retry below; do not create it again.`);
			else {
				if (failure instanceof ApiError && failure.status < 500) { pending.current = null; command.current = null; }
				setUncertain(pending.current !== null); setError(errorMessage(failure));
			}
		} finally { setBusy(false); }
	}
	const details = form?.record ? [
		{ label: 'Code', value: form.record.id }, { label: 'Created by', value: form.record.recordInfo.createdBy },
		{ label: 'Modified by', value: form.record.recordInfo.modifiedBy },
	] : [];
	const fields = form?.definition.fields ?? [];
	const renderField = (field: (typeof fields)[number]) => <ErpField key={field.key}
		field={fieldValueHelp?.[field.key] ? { ...field, valueHelp: fieldValueHelp[field.key] } : field}
		value={values[field.key] ?? null}
		disabled={!editable || busy || Boolean(saved) || uncertain}
		numericFormat={itemMaster ? itemNumericFormat(field) : undefined}
		validationError={invalidField === field.key ? `${field.label} is required.` : undefined}
		onChange={value => { setValues(previous => ({ ...previous, [field.key]: value })); setError(''); setInvalidField(null); command.current = null; }} />;
	const title = itemMaster ? mode === 'new' ? 'Add Item' : `${mode === 'edit' ? 'Edit' : 'View'} Item`
		: `${mode === 'new' ? 'Add' : mode === 'edit' ? 'Edit' : 'View'} ${form?.definition.title ?? 'master'}`;
	const selectedSection = itemSections.find(section => section.id === tab);
	const contents = <>
		{dialog}
		<div className={fullWorkspace ? 'p-5' : 'min-h-0 flex-1 overflow-y-auto p-5'}>
			{!form && !error && <p role="status" className="text-sm text-slate-500">Loading master fields...</p>}
			{error && <div role="alert" className="mb-4 rounded border border-red-200 bg-red-50 p-3 text-xs text-red-700">
				{error}{!form && <Button variant="link" className="h-7 px-1 text-xs" onClick={() => { setError(''); setAttempt(value => value + 1); }}>Retry</Button>}
			</div>}
			{form && <form ref={formRef} className="space-y-4" noValidate={itemMaster} onSubmit={event => {
				event.preventDefault();
				if (fromLookup) event.stopPropagation();
				void save();
			}}>
				{!itemMaster && <div className="rounded-lg border bg-slate-50 p-3 text-xs text-slate-500">
					<p>Code: <strong className="font-mono text-slate-700">{saved?.id ?? form.record?.id ?? 'Generated when saved'}</strong></p>
					<p className="mt-1">Configuration revision {form.definition.revision} · {session.companyName}</p>
					<p className="mt-1">{form.definition.scope === 'site' ? `Current site: ${session.site}` : 'Global within the business database'}
						{' · '}Detailed audit {form.definition.captureAuditValues ? 'on' : 'off'}</p>
				</div>}
				{itemMaster && !fullItem && <>
					{itemQuickFields.map(key => fields.find(field => field.key === key)).map(field => field && renderField(field))}
					<p className="text-xs text-slate-500">The item code is generated on save. To enter paper details or set additional fields before saving, continue to the full form.</p>
				</>}
				{fullItem && <>
					<div role="tablist" aria-label="Item sections" className="flex flex-wrap gap-1 rounded-lg border bg-slate-50 p-1">
						{visibleTabs.map((entry, index) => <button key={entry.id} type="button" role="tab" id={`${id}-${entry.id}`}
							aria-selected={tab === entry.id} aria-controls={`${id}-${entry.id}-panel`} tabIndex={tab === entry.id ? 0 : -1}
							className={`rounded px-3 py-2 text-xs font-medium ${tab === entry.id ? 'bg-white text-slate-900 shadow-sm' : 'text-slate-600 hover:bg-white'}`}
							onClick={() => setTab(entry.id)} onKeyDown={event => {
								const count = visibleTabs.length;
								const next = event.key === 'Home' ? 0 : event.key === 'End' ? count - 1
									: event.key === 'ArrowRight' ? (index + 1) % count : event.key === 'ArrowLeft' ? (index + count - 1) % count : -1;
								if (next < 0) return;
								event.preventDefault();
								setTab(visibleTabs[next].id);
								event.currentTarget.parentElement?.querySelectorAll<HTMLButtonElement>('[role="tab"]')[next]?.focus();
							}}>{entry.label}</button>)}
					</div>
					{visibleTabs.map(entry => <div key={entry.id} role="tabpanel" id={`${id}-${entry.id}-panel`}
						aria-labelledby={`${id}-${entry.id}`} hidden={entry.id !== tab} className="rounded-lg border p-4">
						{entry.id === tab && (tab === 'overview' ? <dl className="grid gap-4 text-sm sm:grid-cols-2 xl:grid-cols-3">
							{[['Item name', values.Name], ['Item code', values.ManualCode], ['ERP record code', form.record?.id],
								['Category', values.ItemType], ['Stock unit', values.SKU], ['Status', values.ActiveYN === 'N' ? 'Inactive' : values.ActiveYN === 'Y' ? 'Active' : null],
								['Current site', session.site], ['Created by', form.record?.recordInfo.createdBy],
								['Modified by', form.record?.recordInfo.modifiedBy]].map(([label, value]) => <div key={label}>
								<dt className="text-xs text-slate-500">{label}</dt><dd className="mt-1 break-words font-medium text-slate-900">{value || '—'}</dd>
							</div>)}
						</dl> : tab === 'vendors' ? <ItemVendors rows={vendors} disabled={detailsDisabled}
							onChange={rows => { setVendors(rows); setError(''); command.current = null; }} />
							: tab === 'specifications' ? <ItemSpecifications rows={specifications} disabled={detailsDisabled}
								onChange={rows => { setSpecifications(rows); setError(''); command.current = null; }} />
							: tab === 'stock' && recordId ? <ItemStockSummary key={`${session.contextVersion}:${recordId}`}
								recordId={recordId} contextVersion={session.contextVersion} /> : <>
							{tab === 'paper' && <p className="mb-3 text-xs text-slate-500">For finished and semi-finished items. If paper details are entered, the code is calculated on save.</p>}
							{tab === 'details' && mode === 'new' && <p className="mb-3 text-xs text-slate-500">Leave the item code blank to generate it on save.</p>}
							<div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-3">{fields.filter(field =>
								selectedSection?.fields.some(key => key === field.key)).map(renderField)}</div>
						</>)}
					</div>)}
				</>}
				{!itemMaster && fields.map(renderField)}
				{mode !== 'view' && !editable && <p role="alert" className="text-xs text-amber-800">You cannot change this master in the current workspace.</p>}
				{mode === 'new' && fromLookup && <p className="text-xs leading-relaxed text-slate-500">
					Saving creates the master immediately. Cancelling the calling form later will not delete it.
				</p>}
				<button type="submit" className="sr-only" tabIndex={-1} disabled={!editable || busy}>Save master</button>
			</form>}
		</div>
		<div className={`shrink-0 border-t bg-white p-3 ${fullItem ? 'sticky bottom-0 z-10 rounded-b-lg' : ''}`}>
			{itemMaster && !fullItem && editable && (onContinueItem || salesItemLookup) && <div className="mb-2">
				<Button type="button" variant="outline" size="sm" disabled={busy || uncertain || Boolean(saved)} onClick={() => {
					if (onContinueItem) { continuing.current = true; onContinueItem(); }
					else setLookupExpanded(true);
				}}>Continue to full form <ArrowRight className="size-4" /></Button>
			</div>}
			<RecordActionBar busy={busy} status={saved ? `Saved ${saved.id}` : uncertain ? 'Save result uncertain; retry unchanged' : dirty ? 'Unsaved master changes' : mode === 'view' ? 'View mode' : 'Ready'}
				details={details} actions={[{ id: 'close', label: fullWorkspace ? 'Back to items' : mode === 'view' || saved ? 'Close' : 'Cancel', icon: fullWorkspace ? ArrowLeft : X, onSelect: close }]}
				primary={editable ? { id: 'save', label: saved ? 'Retry applying saved master' : salesItemLookup ? 'Save & select' : fullItem ? 'Save item' : itemMaster ? 'Save & open' : 'Save master',
					icon: saved ? Check : Save, onSelect: () => formRef.current?.requestSubmit() }
					: fullItem && mode === 'view' && form?.definition.capabilities.edit && onEditItem
						? { id: 'edit', label: 'Edit item', icon: Pencil, onSelect: onEditItem } : undefined} />
		</div>
	</>;
	if (fullWorkspace) return <section className="min-w-0 rounded-lg border bg-white">
		<header className="border-b bg-slate-50 p-5">
			<p className="text-xs text-slate-500">Item Master · {session.companyName} · {session.site}</p>
			<h1 ref={headingRef} tabIndex={-1} className="mt-1 text-xl font-semibold text-slate-900">{title}</h1>
			{form?.record && <p className="mt-1 text-sm text-slate-600">{form.record.values.Name} · {form.record.values.ManualCode || form.record.id}</p>}
		</header>
		{contents}
	</section>;
	return <ErpDrawer title={title} description={itemMaster
		? 'Enter the required details to create a usable item at the current site.'
		: "Shared ERP master form. Visibility follows the registered master's business scope."}
		busy={busy} dismissOnOutside={mode === 'view'} onClose={close} onCloseAutoFocus={event => {
			if (continuing.current) event.preventDefault();
			else onCloseAutoFocus?.(event);
		}}>{contents}</ErpDrawer>;
}
