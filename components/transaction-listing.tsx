import type { ReactNode } from 'react';
import { Ellipsis } from 'lucide-react';
import { Button } from '@/components/ui/button';
import { DropdownMenu, DropdownMenuContent, DropdownMenuTrigger } from '@/components/ui/dropdown-menu';

export function TransactionListingToolbar({ label, children }: { label?: string; children: ReactNode }) {
	return <div className="sticky top-0 z-10 flex min-h-[60px] flex-wrap items-center gap-2 border-b border-slate-200 bg-white px-3 py-2 shadow-xs md:px-5"
		role="group" aria-label={label}>{children}</div>;
}

export function TransactionListingControls({ children }: { children: ReactNode }) {
	return <div className="flex min-w-0 grow basis-full flex-wrap items-center gap-1.5 sm:basis-[26rem] [&>.erp-create-compact]:min-h-8 [&>.erp-create-compact]:w-8">{children}</div>;
}

export function TransactionListingPagination({ label, children }: { label: string; children: ReactNode }) {
	return <div className="ml-auto flex flex-wrap items-center justify-end gap-1" role="group" aria-label={label}>{children}</div>;
}

export function TransactionListingTable({ label, minWidth, children, empty }: {
	label: string; minWidth: number; children: ReactNode; empty?: ReactNode;
}) {
	return <div className="overflow-x-auto border-b border-slate-200 bg-white">
		<table className="w-full table-fixed text-xs" aria-label={label} style={{ minWidth }}>{children}</table>
		{empty}
	</div>;
}

export function TransactionListingSelection({ label, checked, indeterminate = false, disabled, onChange }: {
	label: string; checked: boolean; indeterminate?: boolean; disabled?: boolean; onChange: (checked: boolean) => void;
}) {
	return <input type="checkbox" className="erp-listing-checkbox" aria-label={label} checked={checked} disabled={disabled}
		ref={node => { if (node) node.indeterminate = indeterminate; }}
		onChange={event => onChange(event.target.checked)} />;
}

export function TransactionListingRowMenu({ label, disabled, children }: {
	label: string; disabled?: boolean; children: ReactNode;
}) {
	return <DropdownMenu><DropdownMenuTrigger asChild>
		<Button className="erp-listing-row-action" variant="ghost" size="icon-sm" disabled={disabled} aria-label={label}><Ellipsis /></Button>
	</DropdownMenuTrigger><DropdownMenuContent align="start">{children}</DropdownMenuContent></DropdownMenu>;
}
