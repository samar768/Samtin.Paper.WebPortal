'use client';

import type { ReactNode } from 'react';
import { Plus, ReceiptText, Trash2 } from 'lucide-react';
import { Button } from '@/components/ui/button';
import { ErpLookup } from '@/components/erp-lookup';
import { ErpNumericInput, ErpTextInput } from '@/components/erp-input';
import { GridScrollViewport } from '@/components/grid-scroll-viewport';
import type { DataRow } from '@/lib/poc-api';
import type { InvoiceDocument, Line, Paper } from './invoice-model';

export const inputClass = 'h-8 rounded border-slate-200 text-xs shadow-none md:text-xs';

/** What a grid cell can read and change for its row. */
export type CellContext = {
	line: Line; index: number; path: string; formId: string; disabled: boolean; errors: Record<string, string>;
	header: DataRow; capabilities: InvoiceDocument['capabilities']; orderBased: boolean;
	setLine: (values: Partial<Line>) => void; setPaper: (values: Partial<Paper>) => void;
};

/** One configurable grid column; a profile lists its columns in Windows grid order. */
export type LineColumn = { key: string; label: string; width: number; align?: 'right'; required?: boolean; cell: (context: CellContext) => ReactNode };

export function readCell(value: string | null | undefined, align?: 'right') {
	return <span className={`block truncate ${align === 'right' ? 'text-right tabular-nums' : 'text-slate-600'}`} title={value ?? undefined}>{value || '—'}</span>;
}

export function textCell(context: CellContext, label: string, value: string, onValue: (value: string) => void,
	options: { maxLength?: number; locked?: boolean; path?: string } = {}) {
	return <ErpTextInput className={inputClass} aria-label={`${label} for row ${context.index + 1}`} value={value} maxLength={options.maxLength}
		disabled={context.disabled || Boolean(options.locked)} aria-invalid={Boolean(options.path && context.errors[options.path])}
		data-validation-path={options.path} onValueChange={onValue} />;
}

export function numberCell(context: CellContext, label: string, value: string | null, onValue: (value: string) => void,
	options: { locked?: boolean; path?: string; whole?: boolean } = {}) {
	return <ErpNumericInput decimal={!options.whole} className={inputClass} aria-label={`${label} for row ${context.index + 1}`}
		value={value ?? ''} disabled={context.disabled || Boolean(options.locked)} aria-invalid={Boolean(options.path && context.errors[options.path])}
		data-validation-path={options.path} onValueChange={onValue} />;
}

export function lookupCell(context: CellContext, lookupId: string, label: string, value: string | null,
	onSelect: (code: string | null, name?: string, cells?: DataRow) => void,
	options: { locked?: boolean; path?: string; fallback?: string | null; required?: boolean; filters?: Record<string, string | null | undefined> } = {}) {
	return <ErpLookup id={`${context.formId}-${context.line.key}-${lookupId}`} lookupId={lookupId} label={`${label} for row ${context.index + 1}`}
		value={value} required={Boolean(options.required)} disabled={context.disabled || Boolean(options.locked)} fallbackLabel={options.fallback}
		filters={options.filters} validationError={options.path ? context.errors[options.path] : undefined} validationPath={options.path}
		onChange={(code, name, option) => onSelect(code, name, option?.cells)} />;
}

/** Shared item grid of the invoice forms: row number, profile columns, the per-row tax structure and row removal. */
export function InvoiceLineGrid({ title, hint, columns, minWidth, lines, context, writable, busy, canAdd, emptyMessage, totals,
	onAdd, onRemove, onTax, onLine, onPaper }: {
	title: string; hint: string; columns: LineColumn[]; minWidth: number; lines: Line[];
	context: Omit<CellContext, 'line' | 'index' | 'path' | 'setLine' | 'setPaper'>;
	writable: boolean; busy: boolean; canAdd: boolean; emptyMessage: string; totals: ReactNode;
	onAdd: () => void; onRemove: (key: string) => void; onTax: (key: string) => void;
	onLine: (key: string, values: Partial<Line>) => void; onPaper: (key: string, values: Partial<Paper>) => void;
}) {
	return <section className="overflow-hidden rounded-lg border border-slate-200 bg-white">
		<div className="flex items-center justify-between border-b border-slate-200 p-3">
			<div><h2 className="font-semibold text-slate-900">{title} <span className="font-normal text-slate-400">({lines.filter(line => line.itemCode).length})</span></h2>
				<p className="text-[11px] text-slate-400">{hint}</p></div>
			{writable && <Button className="h-8 text-xs" variant="outline" disabled={busy || !canAdd || lines.length >= 200} onClick={onAdd}>
				<Plus className="size-3" />Add line</Button>}
		</div>
		<GridScrollViewport className="max-h-[48vh]" label={`Invoice ${title.toLowerCase()}`}>
			<table className="erp-grid w-full table-fixed text-xs" style={{ minWidth }}>
				<colgroup><col style={{ width: 32 }} />{columns.map(column => <col key={column.key} style={{ width: column.width }} />)}
					<col style={{ width: 36 }} /><col style={{ width: 36 }} /></colgroup>
				<thead className="sticky top-0 z-10 bg-slate-50 text-left text-slate-500"><tr>
					<th scope="col">#</th>
					{columns.map(column => <th key={column.key} scope="col" className={column.align === 'right' ? 'text-right' : undefined}>
						{column.label}{column.required && <span className="text-red-500"> *</span>}</th>)}
					<th scope="col">Tax</th><th scope="col"><span className="sr-only">Actions</span></th>
				</tr></thead>
				<tbody>{lines.map((line, index) => {
					const cell: CellContext = { ...context, line, index, path: `lines[${index}]`,
						setLine: values => onLine(line.key, values), setPaper: values => onPaper(line.key, values) };
					return <tr key={line.key} aria-label={`Item row ${index + 1}`}>
						<td className="text-center text-slate-400">{index + 1}</td>
						{columns.map(column => <td key={column.key}>{column.cell(cell)}</td>)}
						<td><Button variant="ghost" className="size-8 p-0 text-blue-600" aria-label={`Tax and expenses for row ${index + 1}`}
							title={writable ? 'Edit tax and expenses' : 'View tax and expenses'} disabled={!line.expenses.length}
							onClick={() => onTax(line.key)}><ReceiptText className="size-3.5" /></Button></td>
						<td>{writable && <Button variant="ghost" className="size-7 text-slate-400 hover:text-red-600" aria-label={`Remove row ${index + 1}`}
							disabled={busy} onClick={() => onRemove(line.key)}><Trash2 className="size-3.5" /></Button>}</td>
					</tr>;
				})}</tbody>
			</table>
			{!lines.length && <p className="p-6 text-center text-slate-400">{emptyMessage}</p>}
		</GridScrollViewport>
		<div className="border-t border-slate-200 bg-slate-50 px-3 py-2" aria-label="Item totals and credit">{totals}</div>
	</section>;
}
