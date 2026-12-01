import type { ReactNode } from 'react';

export function VoucherTypeField({ value, options, disabled, onChange, showCode = true, children }: {
	value: string;
	options: readonly { code: string; label: string; canSave?: boolean }[] | null | undefined;
	disabled: boolean;
	onChange: (value: string) => void;
	showCode?: boolean;
	children?: ReactNode;
}) {
	return <label className="block space-y-1 text-[11px] text-slate-500">
		<span>Voucher type</span>
		<select className="h-8 w-full rounded-md border border-input bg-background px-2 text-xs text-foreground"
			value={value} disabled={disabled} onChange={event => onChange(event.currentTarget.value)}>
			{!options?.some(voucher => voucher.code === value) && <option value={value}>{value || 'Select voucher type'}</option>}
			{options?.map(voucher => <option key={voucher.code} value={voucher.code}>
				{voucher.label}{showCode ? ` (${voucher.code})` : ''}{voucher.canSave === false ? ' - Preview only' : ''}
			</option>)}
		</select>
		{children}
	</label>;
}
