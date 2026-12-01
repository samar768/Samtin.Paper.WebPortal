'use client';

import { X } from 'lucide-react';
import { Button } from '@/components/ui/button';
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { ExpenseEditor } from '@/components/expense-editor';
import type { DataRow } from '@/lib/poc-api';

/** Per-row tax and expense structure (Windows OH button / FGSTR_LN). Changes apply to the row and the caller recalculates. */
export function LineTaxDialog({ open, rowNumber, itemName, rows, disabled, onChange, onClose }: {
	open: boolean; rowNumber: number; itemName?: string | null; rows: DataRow[]; disabled: boolean;
	onChange: (rows: DataRow[]) => void; onClose: () => void;
}) {
	return <Dialog open={open} onOpenChange={value => { if (!value) onClose(); }}>
		<DialogContent className="sm:max-w-2xl">
			<DialogHeader><DialogTitle>Tax and expenses · Row {rowNumber}</DialogTitle>
				<DialogDescription>{itemName ?? 'Item'} · Changes apply to this row and recalculate the document.</DialogDescription></DialogHeader>
			<div className="max-h-[55vh] overflow-auto">
				<ExpenseEditor label="Item tax and expenses" rows={rows} disabled={disabled} onChange={onChange} />
			</div>
			<DialogFooter><Button onClick={onClose}><X className="size-3.5" />Close</Button></DialogFooter>
		</DialogContent>
	</Dialog>;
}
