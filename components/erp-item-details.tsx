'use client';

import { useEffect, useState } from 'react';
import { ErpLookup } from '@/components/erp-lookup';
import { Button } from '@/components/ui/button';
import { ErpNumericInput, ErpTextInput } from '@/components/erp-input';
import { api, errorMessage } from '@/lib/poc-api';
import { itemStockSchema, type ItemSpecification, type ItemStock, type ItemVendor } from '@/lib/erp-masters';

export type GridRow<T> = T & { rowId: string };

export function ItemVendors({ rows, onChange, disabled }: {
	rows: GridRow<ItemVendor>[]; onChange: (rows: GridRow<ItemVendor>[]) => void; disabled: boolean;
}) {
	function edit(rowId: string, value: Partial<ItemVendor>) {
		onChange(rows.map(row => row.rowId === rowId ? { ...row, ...value } : row));
	}
	return <section className="space-y-2">
		<h2 className="text-sm font-semibold">Approved Vendors</h2>
		{rows.length ? <div className="overflow-x-auto"><table className="w-full min-w-[36rem] text-left text-xs">
			<thead className="bg-slate-50"><tr>{['Vendor', 'Purchase rate', 'Landed rate', 'Remark', ...(!disabled ? ['Actions'] : [])]
				.map(label => <th key={label} scope="col" className="p-2">{label}</th>)}</tr></thead>
			<tbody>{rows.map((row, index) => <tr key={row.rowId} className="border-b">
				<td className="w-52 p-2"><ErpLookup lookupId="item-master-vendors" id={`vendor-${row.rowId}`} required label={`Vendor ${index + 1}`} value={row.code || null}
					disabled={disabled} onChange={code => edit(row.rowId, { code: code ?? '' })} /></td>
				{(['purchaseRate', 'landedRate'] as const).map((field, position) => <td key={field} className="p-2">
					<ErpNumericInput aria-label={`${position === 0 ? 'Purchase rate' : 'Landed rate'} ${index + 1}`}
						value={row[field] ?? ''} disabled={disabled} maxLength={28} decimal signed={false}
						onValueChange={value => edit(row.rowId, { [field]: value || null })} />
				</td>)}
				<td className="p-2"><ErpTextInput aria-label={`Remark ${index + 1}`} value={row.remark ?? ''} disabled={disabled} maxLength={100}
					onValueChange={value => edit(row.rowId, { remark: value || null })} /></td>
				{!disabled && <td className="p-2"><Button type="button" variant="ghost" size="sm" aria-label={`Remove vendor ${index + 1}`}
					onClick={() => onChange(rows.filter(entry => entry.rowId !== row.rowId))}>Remove</Button></td>}
			</tr>)}</tbody>
		</table></div> : <p className="text-xs text-slate-500">No approved vendors.</p>}
		{!disabled && <Button type="button" size="sm" variant="outline" disabled={rows.length >= 100}
			onClick={() => onChange([...rows, { rowId: crypto.randomUUID(), code: '', purchaseRate: null, landedRate: null, remark: null }])}>Add vendor</Button>}
	</section>;
}

export function ItemSpecifications({ rows, onChange, disabled }: {
	rows: GridRow<ItemSpecification>[]; onChange: (rows: GridRow<ItemSpecification>[]) => void; disabled: boolean;
}) {
	function edit(rowId: string, value: Partial<ItemSpecification>) {
		onChange(rows.map(row => row.rowId === rowId ? { ...row, ...value } : row));
	}
	return <section className="space-y-2">
		<h2 className="text-sm font-semibold">Specifications</h2>
		{rows.length ? <div className="overflow-x-auto"><table className="w-full min-w-[26rem] text-left text-xs">
			<thead className="bg-slate-50"><tr>{['Specification', 'Default value', ...(!disabled ? ['Actions'] : [])]
				.map(label => <th key={label} scope="col" className="p-2">{label}</th>)}</tr></thead>
			<tbody>{rows.map((row, index) => <tr key={row.rowId} className="border-b">
				<td className="w-56 p-2"><ErpLookup lookupId="item-master-specifications" id={`spec-${row.rowId}`} required label={`Specification ${index + 1}`} value={row.code || null}
					disabled={disabled} onChange={code => edit(row.rowId, { code: code ?? '' })} /></td>
				<td className="p-2"><ErpTextInput aria-label={`Default value ${index + 1}`} value={row.value} disabled={disabled} maxLength={100}
					onValueChange={value => edit(row.rowId, { value })} /></td>
				{!disabled && <td className="p-2"><Button type="button" variant="ghost" size="sm" aria-label={`Remove specification ${index + 1}`}
					onClick={() => onChange(rows.filter(entry => entry.rowId !== row.rowId))}>Remove</Button></td>}
			</tr>)}</tbody>
		</table></div> : <p className="text-xs text-slate-500">No specifications.</p>}
		{!disabled && <Button type="button" size="sm" variant="outline" disabled={rows.length >= 100}
			onClick={() => onChange([...rows, { rowId: crypto.randomUUID(), code: '', value: '' }])}>Add specification</Button>}
	</section>;
}

export function ItemStockSummary({ recordId, contextVersion }: { recordId: string; contextVersion: string }) {
	const [result, setResult] = useState<{ stock: ItemStock } | { error: string } | null>(null);
	const [attempt, setAttempt] = useState(0);
	useEffect(() => {
		const controller = new AbortController();
		api(`/masters/item-master/records/${encodeURIComponent(recordId)}/stock`, itemStockSchema,
			{ signal: controller.signal, headers: { 'X-ERP-Context': contextVersion } })
			.then(stock => { if (!controller.signal.aborted) setResult({ stock }); })
			.catch((failure: unknown) => { if (!controller.signal.aborted) setResult({ error: errorMessage(failure) }); });
		return () => controller.abort();
	}, [recordId, contextVersion, attempt]);
	if (!result) return <p role="status" className="text-xs text-slate-500">Loading stock summary…</p>;
	if ('error' in result) return <div role="alert" className="text-sm text-red-700">{result.error}
		<Button type="button" variant="link" onClick={() => { setResult(null); setAttempt(value => value + 1); }}>Retry</Button></div>;
	const stock = result.stock;
	const rows = [
		['Opening', stock.openingQuantity, stock.openingValue], ['Received', stock.receivedQuantity, stock.receivedValue],
		['Issued', stock.issuedQuantity, stock.issuedValue], ['Closing', stock.closingQuantity, stock.closingValue],
	];
	const format = (value: string | number, digits: number) =>
		Number(value).toLocaleString(undefined, { minimumFractionDigits: digits, maximumFractionDigits: digits });
	return <section className="space-y-3">
		<p className="text-xs text-slate-500">Site {stock.site} · {stock.fromDate} to {stock.toDate} · All godowns · FIFO valuation</p>
		<div className="overflow-x-auto"><table className="w-full text-left text-xs tabular-nums">
			<thead className="bg-slate-50"><tr>{['Movement', `Quantity${stock.unit ? ` (${stock.unit})` : ''}`, 'Rate', 'Value']
				.map(label => <th scope="col" key={label} className="p-2">{label}</th>)}</tr></thead>
			<tbody>{rows.map(([label, qty, value]) => <tr key={label} className={label === 'Closing' ? 'border-t bg-slate-50 font-semibold' : 'border-t'}>
				<th scope="row" className="p-2">{label}</th><td className="p-2">{format(qty, 3)}</td>
				<td className="p-2">{Number(Number(qty).toFixed(3)) === 0 ? '—' :
					format(Number(Number(value).toFixed(2)) / Number(Number(qty).toFixed(3)), 2)}</td>
				<td className="p-2">{format(value, 2)}</td>
			</tr>)}</tbody>
		</table></div>
	</section>;
}
