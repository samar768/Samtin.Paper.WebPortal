'use client';

import { ExpenseEditor } from '@/components/expense-editor';
import type { HeaderAccountSelection, SavedAllocation } from '@/lib/expense-structure';
import type { DataRow } from '@/lib/poc-api';

/** Header expense structure and document totals (Windows FGSTR) with Show, Refresh and Exclude From Costing. */
export function HeaderExpenseSection({ rows, disabled, errors, allocations, onRefresh, onChange, emptyMessage, accounts, label = 'Expenses and totals' }: {
	rows: DataRow[]; disabled: boolean; errors: Record<string, string>; allocations: SavedAllocation[];
	onRefresh?: () => void; onChange: (rows: DataRow[]) => void; emptyMessage: string; label?: string;
	/** Configured account lookup and commit for posting-account changes in Show; omitted where the transaction cannot post. */
	accounts?: { lookupId: string; onApply: (selections: HeaderAccountSelection[]) => void };
}) {
	return <section className="min-w-0 space-y-2 rounded-lg border border-slate-200 bg-white p-3">
		<h2 className="text-xs font-semibold">{label}</h2>
		<ExpenseEditor label={label} rows={rows} disabled={disabled} path="headerExpenses" errors={errors}
			headerActions={{ allocations, onRefresh, accounts }} onChange={onChange} />
		{!rows.length && <p className="text-xs text-slate-500">{emptyMessage}</p>}
	</section>;
}
