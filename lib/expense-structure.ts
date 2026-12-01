import type { DataRow } from './poc-api';

export function expenseSide(row: DataRow) {
	return (row.DrCr ?? row.DRCR)?.trim().toUpperCase();
}

export function costingStructure(rows: DataRow[]) {
	const target = rows.findIndex(row => row.CalLValOn?.trim().toUpperCase() === 'Y');
	const formula = target < 0 ? '' : (rows[target].ExcludeFormula?.toUpperCase() ?? '');
	const candidates = target < 0 ? [] : rows.slice(0, target).filter(row =>
		row.ExpType?.trim().toUpperCase() === 'A' && row.ExpCode?.trim() && row.ExpShortCode?.trim());
	return {
		candidates,
		excluded: candidates.filter(row => formula.includes(`[${row.ExpShortCode!.trim().toUpperCase()}]`)).map(row => row.ExpCode!.trim()),
	};
}

/** FrmStructureExclude: subtract the selected additions from the landed-value formula, keeping the original formula. */
export function applyCostingExclusions(rows: DataRow[], excluded: string[]) {
	const target = rows.findIndex(row => row.CalLValOn?.trim().toUpperCase() === 'Y');
	if (target < 0) return rows;
	const codes = new Set(excluded.map(code => code.trim().toUpperCase()));
	const references = costingStructure(rows).candidates.filter(row => codes.has(row.ExpCode!.trim().toUpperCase()))
		.map(row => `[${row.ExpShortCode!.trim()}]`);
	const costing = rows[target];
	const actual = costing.ActualFormula?.trim() || costing.FormulaString?.trim() || '';
	const subtraction = references.length ? ` - (${references.join('+')})` : '';
	return rows.map((row, index) => index === target
		? { ...row, ActualFormula: actual, ExcludeFormula: subtraction, FormulaString: actual + subtraction } : row);
}

export function expenseAmountTotal(rows: DataRow[]) {
	let scaled = BigInt(0);
	let precision = 0;
	const ten = BigInt(10);
	for (const row of rows) {
		const text = row.Amount?.trim() || '0';
		const parts = /^([+-]?)(\d*)(?:\.(\d*))?(?:e([+-]?\d+))?$/i.exec(text);
		if (!parts || !(parts[2] || parts[3])) return 'Unavailable';
		const [, sign, whole, fraction = '', exponent = '0'] = parts;
		const power = Number(exponent);
		if (!Number.isSafeInteger(power) || Math.abs(power) > 324) return 'Unavailable';
		const places = fraction.length - power;
		const nextPrecision = Math.max(precision, places);
		const amount = BigInt(`${sign}${whole}${fraction}`);
		scaled = scaled * ten ** BigInt(nextPrecision - precision) + amount * ten ** BigInt(nextPrecision - places);
		precision = nextPrecision;
	}
	const negative = scaled < BigInt(0);
	const absolute = negative ? -scaled : scaled;
	const factor = ten ** BigInt(Math.abs(precision - 2));
	const cents = precision <= 2 ? absolute * factor : (absolute + factor / BigInt(2)) / factor;
	const text = cents.toString().padStart(3, '0');
	return `${negative && cents !== BigInt(0) ? '-' : ''}${text.slice(0, -2)}.${text.slice(-2)}`;
}

export type AccountSplit = { accountCode: string | null; accountName: string | null; amount: string };
/** A header head's posting account and multi-account split chosen in Show (Windows FrmStructure / FrmStructureMA). */
export type HeaderAccountSelection = { sNo: string; account: string | null; accountName: string | null; allocations: AccountSplit[] };
export type SavedAllocation = { expenseCode: string; accountCode: string; accountName: string | null; amount: string | null };

/** FrmStructure: only a head with a debit/credit side whose configuration does not mark the account read-only (AcEditable N). */
export function accountEditable(row: DataRow) {
	return Boolean(expenseSide(row)) && row.AcEditable?.trim().toUpperCase() !== 'N';
}

const negated = (amount: string) => amount.trim().startsWith('-') ? amount.trim().slice(1) : `-${amount.trim() || '0'}`;

/** FrmStructureMA "To Bifurcate": head amount less the entered split amounts. */
export function splitRemaining(headAmount: string | null, splits: AccountSplit[]) {
	return expenseAmountTotal([{ Amount: headAmount }, ...splits.map(split => ({ Amount: negated(split.amount) }))]);
}

/** FrmStructureMA.FChkGrid and OK: each used row needs an account and a nonzero amount, and the split is full or empty. */
export function splitProblem(headAmount: string | null, splits: AccountSplit[]) {
	const used = splits.filter(split => split.accountCode || isNonzero(split.amount));
	const invalid = used.find(split => expenseAmountTotal([{ Amount: split.amount }]) === 'Unavailable');
	if (invalid) return 'Enter each split amount as a number.';
	if (used.some(split => !split.accountCode)) return 'Select the account of each split row.';
	if (used.some(split => !isNonzero(split.amount))) return 'Enter the amount of each split row.';
	const remaining = splitRemaining(headAmount, used);
	return used.length && remaining !== '0.00' ? 'Split the full amount.' : null;
}

const isNonzero = (amount: string) => !['0.00', '-0.00', 'Unavailable'].includes(expenseAmountTotal([{ Amount: amount }]));

/** Splits for display: a selection replaces its head's saved splits. */
export function effectiveAllocations(rows: DataRow[], saved: SavedAllocation[], selections: HeaderAccountSelection[]): SavedAllocation[] {
	const replaced = selections.map(selection => ({
		code: rows.find(row => row.SNo === selection.sNo)?.ExpCode?.trim() ?? '', selection }));
	const codes = new Set(replaced.map(item => item.code.toUpperCase()));
	return [...saved.filter(allocation => !codes.has(allocation.expenseCode.trim().toUpperCase())),
		...replaced.flatMap(({ code, selection }) => selection.allocations.map(split => ({
			expenseCode: code, accountCode: split.accountCode ?? '', accountName: split.accountName, amount: split.amount })))];
}
