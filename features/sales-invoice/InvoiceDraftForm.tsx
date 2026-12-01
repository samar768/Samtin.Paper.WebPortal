'use client';

import { useEffect, useId, useRef, useState } from 'react';
import { Calculator, Plus, Trash2, X } from 'lucide-react';
import { z } from 'zod';
import { ErpNumericInput } from '@/components/erp-input';
import { ErpLookup } from '@/components/erp-lookup';
import { GridScrollViewport } from '@/components/grid-scroll-viewport';
import { RecordActionBar } from '@/components/record-action-bar';
import { TransactionFields, TransactionHeading } from '@/components/transaction-form';
import { Button } from '@/components/ui/button';
import { api, errorMessage } from '@/lib/poc-api';

const previewSchema = z.object({
	lines: z.array(z.object({ secondaryQuantity: z.number().nullable(), gross: z.number() })),
	gross: z.number(),
});
type Line = { id: number; item: string | null; quantity: string; rate: string };
const blank = (id: number): Line => ({ id, item: null, quantity: '', rate: '' });
const hasInput = (line: Line) => Boolean(line.item || line.quantity || line.rate);

/** General invoice draft: Windows-style buyer/item selection with a server gross preview. Saving is not enabled. */
export function InvoiceDraftForm({ contextVersion, listHref, onClose, onStatus }: {
	contextVersion: string; listHref: string; onClose: () => void;
	onStatus: (dirty: boolean, busy: boolean) => void;
}) {
	const [location, setLocation] = useState('local');
	const [buyer, setBuyer] = useState<string | null>(null);
	const [lines, setLines] = useState([blank(0)]);
	const [preview, setPreview] = useState<z.infer<typeof previewSchema>>();
	const [error, setError] = useState('');
	const [busy, setBusy] = useState(false);
	const request = useRef<AbortController | null>(null);
	const nextId = useRef(1);
	const formId = useId();
	const dirty = Boolean(buyer || location !== 'local' || lines.some(hasInput));
	useEffect(() => onStatus(dirty, busy), [busy, dirty, onStatus]);
	useEffect(() => () => request.current?.abort(), []);

	function invalidate() { setPreview(undefined); setError(''); }
	function update(id: number, patch: Partial<Line>) {
		setLines(current => current.map(line => line.id === id ? { ...line, ...patch } : line));
		invalidate();
	}
	async function calculate() {
		const active = lines.filter(hasInput);
		invalidate();
		if (!buyer || !active.length || active.some(line => !line.item || !/^\d+(?:\.\d{1,3})?$/.test(line.quantity)
			|| Number(line.quantity) <= 0 || !/^\d+(?:\.\d{1,3})?$/.test(line.rate))) {
			setError('Select a buyer and item for each entered line. Enter a positive SKU quantity and a rate with up to 3 decimal places.');
			return;
		}
		const controller = new AbortController();
		request.current = controller;
		setBusy(true);
		try {
			const result = await api('/invoices/general/preview', previewSchema, {
				method: 'POST', signal: controller.signal, headers: { 'X-ERP-Context': contextVersion },
				body: JSON.stringify({ buyer, location, lines: active.map(line => ({
					item: line.item, quantity: Number(line.quantity), rate: Number(line.rate),
				})) }),
			});
			if (!controller.signal.aborted) setPreview(result);
		} catch (failure) {
			if (!controller.signal.aborted) setError(errorMessage(failure));
		} finally {
			if (!controller.signal.aborted) setBusy(false);
		}
	}
	const activeIds = lines.filter(hasInput).map(line => line.id);
	return <div className="space-y-3">
		<TransactionHeading href={listHref} backLabel="Sales invoices" title="New General invoice">
			{dirty ? 'Unsaved changes' : 'New draft'} · General
		</TransactionHeading>
		<p className="rounded border border-amber-200 bg-amber-50 p-2 text-xs text-amber-800">
			Preview calculates SKU-based quantities and gross only. Saving, tax, expenses, numbering and posting are not enabled.
		</p>
		{error && <p role="alert" className="rounded border border-red-200 bg-red-50 p-3 text-xs text-red-700">{error}</p>}
		<TransactionFields title="Invoice details">
			<label className="block space-y-1 text-[11px] text-slate-500"><span>Buyer location</span>
				<select className="h-8 w-full rounded-md border border-input bg-background px-2 text-xs text-foreground" disabled={busy} value={location} onChange={event => {
					setLocation(event.currentTarget.value); setBuyer(null); invalidate();
				}}>
					<option value="local">Local</option><option value="central">Central</option><option value="foreign">Out of country</option>
				</select>
			</label>
			<div className="space-y-1 text-[11px] text-slate-500"><label htmlFor={`${formId}-buyer`}>Buyer</label>
				<ErpLookup id={`${formId}-buyer`} label="Buyer" lookupId={`invoice-general-buyers-${location}`} value={buyer}
					disabled={busy} required onChange={value => { setBuyer(value); invalidate(); }} />
			</div>
		</TransactionFields>
		<section className="overflow-hidden rounded-lg border border-slate-200 bg-white">
			<div className="flex items-center justify-between border-b border-slate-200 px-3 py-2 text-xs">
				<h2 className="font-semibold text-slate-900">Items <span className="font-normal text-slate-400">({activeIds.length})</span></h2>
				<Button size="sm" variant="outline" disabled={busy || lines.length >= 100} onClick={() => {
					const id = nextId.current++; setLines(current => [...current, blank(id)]); invalidate();
				}}><Plus className="size-3.5" />Add line</Button>
			</div>
			<GridScrollViewport className="max-h-[48vh]" label="Invoice draft items">
				<table className="w-full min-w-[46rem] text-left text-xs">
					<thead className="erp-listing-head"><tr>{['Item', 'SKU quantity', 'SKU rate', 'Secondary quantity', 'Gross', 'Action'].map(label =>
						<th scope="col" key={label} className="px-2 py-2">{label}</th>)}</tr></thead>
					<tbody>{lines.map((line, index) => {
						const calculated = preview?.lines[activeIds.indexOf(line.id)];
						return <tr key={line.id} className="border-t">
							<td className="min-w-52 p-2"><ErpLookup id={`${formId}-item-${line.id}`} label={`Line ${index + 1} item`}
								lookupId="invoice-general-items" value={line.item} disabled={busy} required
								onChange={item => update(line.id, { item })} /></td>
							<td className="p-2"><ErpNumericInput aria-label={`Line ${index + 1} SKU quantity`} decimal maxLength={11} className="h-8 text-xs"
								disabled={busy} value={line.quantity} onValueChange={quantity => update(line.id, { quantity })} /></td>
							<td className="p-2"><ErpNumericInput aria-label={`Line ${index + 1} SKU rate`} decimal maxLength={11} className="h-8 text-xs"
								disabled={busy} value={line.rate} onValueChange={rate => update(line.id, { rate })} /></td>
							<td className="p-2 tabular-nums">{calculated?.secondaryQuantity ?? '—'}</td>
							<td className="p-2 tabular-nums">{calculated?.gross.toFixed(3) ?? '—'}</td>
							<td className="p-2"><Button variant="ghost" className="size-7 text-slate-400 hover:text-red-600" disabled={busy || lines.length === 1}
								aria-label={`Remove line ${index + 1}`} onClick={() => { setLines(current => current.filter(value => value.id !== line.id)); invalidate(); }}><Trash2 className="size-3.5" /></Button></td>
						</tr>;
					})}</tbody>
				</table>
			</GridScrollViewport>
			<div className="border-t border-slate-200 bg-slate-50 px-3 py-2 text-xs">
				<p role="status">Gross preview: <strong className="tabular-nums">{preview?.gross.toFixed(2) ?? '—'}</strong></p>
			</div>
		</section>
		<RecordActionBar actions={[{ id: 'cancel', icon: X, label: 'Cancel draft', onSelect: onClose }]} busy={busy}
			status={dirty ? 'Unsaved changes' : 'New draft'}
			primary={{ id: 'preview', icon: Calculator, label: 'Preview', onSelect: () => void calculate() }} />
	</div>;
}
