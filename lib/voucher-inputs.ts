import type { DataRow } from './poc-api';

/** Only user inputs of a voucher structure reach the server: each editable rate or amount, keyed by SNo. */
export function expenseInputs(rows: DataRow[]) {
	return rows.flatMap(row => {
		if (!row.SNo) return [];
		const input: Record<string, string | null> = { SNo: row.SNo };
		if (row.PerEditable === 'Y') input.Per = row.Per ?? '0';
		if (row.AmtEditable === 'Y') input.Amount = row.Amount ?? '0';
		return Object.keys(input).length > 1 ? [input] : [];
	});
}

/** Voucher terms as submitted: lookup terms by their selected code, others by value. */
export function termInputs(terms: DataRow[]) {
	return terms.filter(term => term.Code).map(term => term.LookupId
		? { Code: term.Code, ValueCode: term.ValueCode ?? null } : { Code: term.Code, Value: term.Value ?? null });
}
