'use client';

import { VoucherTermsEditor } from '@/components/voucher-terms-editor';
import type { DataRow } from '@/lib/poc-api';

/** Voucher terms tab (Windows FGTnC): the configured terms, or why none are shown. */
export function TermsPanel({ terms, disabled, errors, emptyMessage, onChange }: {
	terms: DataRow[]; disabled: boolean; errors: Record<string, string>; emptyMessage: string;
	onChange: (terms: DataRow[]) => void;
}) {
	if (!terms.length) return <p className="text-xs text-slate-600">{emptyMessage}</p>;
	return <VoucherTermsEditor terms={terms} disabled={disabled} errors={errors}
		onChange={(code, values) => onChange(terms.map(term => term.Code === code ? { ...term, ...values } : term))} />;
}
