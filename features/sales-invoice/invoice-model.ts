import { z } from 'zod';
import { rowSchema, rowsSchema, type DataRow } from '@/lib/poc-api';
import { costingStructure, type HeaderAccountSelection } from '@/lib/expense-structure';
import { expenseInputs, termInputs } from '@/lib/voucher-inputs';

const text = z.string().nullable();
export const paperSchema = z.object({
	bfCode: text, bfName: text, gsmCode: text, gsmName: text, size: text, height: text, sizeUnit: text, sizeCm: text, sizeInch: text,
	reelNo: text, reelFromDocId: text, sheets: text, reams: text, reamWeight: text, calculatedWeight: text, grain: text,
});
export const lineSchema = z.object({
	lineNumber: text, ordDocId: text, orderNo: text, itemCode: text, itemName: text, itemType: text, orderRequired: z.boolean(),
	description: text, pack: text, qty: text, unit: text, rate: text, amount: text, service: z.boolean(), expenses: rowsSchema,
	paper: paperSchema.nullable().optional(),
});
export const confirmationSchema = z.object({ code: z.string(), message: z.string() });
export const documentSchema = z.object({
	profile: z.string(), id: text, version: text, header: rowSchema, lines: z.array(lineSchema), headerExpenses: rowsSchema,
	headerAllocations: z.array(z.object({ expenseCode: z.string(), accountCode: z.string(), accountName: text, amount: text })),
	terms: rowsSchema,
	totals: z.object({ count: z.string(), quantity: z.string(), amount: z.string(), netAmount: z.string() }),
	credit: z.object({ balance: z.string(), limit: z.string(), document: z.string(), available: z.string() }).nullable(),
	numbers: z.object({ voucherNumber: text, reference: text, serialNumber: text, bookNumber: text, final: z.boolean(),
		referenceConfigured: z.boolean(), bookNumbersShown: z.boolean() }),
	lockReason: text,
	recordInfo: z.object({ createdBy: text, modifiedBy: text, approvedBy: text, enteredOn: text }).nullable(),
	eInvoice: z.object({ irn: text, cancelled: z.boolean() }).nullable(),
	capabilities: z.object({ edit: z.boolean(), delete: z.boolean(), print: z.boolean(), changeDate: z.boolean(), manualReelNo: z.boolean() }),
	confirmations: z.array(confirmationSchema), notices: z.array(z.string()),
});
export const vouchersSchema = z.array(z.object({ code: z.string(), label: z.string() }));
export const orderSchema = z.object({ docId: z.string(), orderNo: z.string(), date: text });
export const referenceSchema = z.object({ header: rowSchema, credit: documentSchema.shape.credit, orders: z.array(orderSchema).nullable() });
export const supplementarySchema = z.object({ header: rowSchema, lines: z.array(lineSchema), headerExpenses: rowsSchema });

export type Paper = z.infer<typeof paperSchema>;
export type InvoiceDocument = z.infer<typeof documentSchema>;
export type InvoiceOrder = z.infer<typeof orderSchema>;
export type ServerLine = z.infer<typeof lineSchema>;
export type Line = Omit<ServerLine, 'paper'> & { key: string; paper: Paper };
export type Draft = { header: DataRow; lines: Line[]; headerExpenses: DataRow[]; terms: DataRow[]; templateHeader?: boolean;
	/** Posting accounts and splits changed in Show, sent until the structure is replaced or the invoice reloaded. */
	headerAccounts?: HeaderAccountSelection[] };

/** Records Show selections: replaces earlier choices for the same heads and shows the chosen accounts at once. */
export function withHeaderAccounts(draft: Draft, selections: HeaderAccountSelection[]): Draft {
	const bySNo = new Map(selections.map(selection => [selection.sNo, selection]));
	return {
		...draft,
		headerAccounts: [...(draft.headerAccounts ?? []).filter(selection => !bySNo.has(selection.sNo)), ...selections],
		headerExpenses: draft.headerExpenses.map(row => {
			const selection = row.SNo ? bySNo.get(row.SNo) : undefined;
			return selection ? { ...row, Account: selection.account, AccountName: selection.accountName } : row;
		}),
	};
}

export const blankPaper = (): Paper => ({ bfCode: null, bfName: null, gsmCode: null, gsmName: null, size: '', height: '', sizeUnit: null,
	sizeCm: null, sizeInch: null, reelNo: '', reelFromDocId: null, sheets: '', reams: '', reamWeight: null, calculatedWeight: null, grain: null });

let lineSequence = 0;
export const nextKey = () => `line-${++lineSequence}`;
export const blankLine = (): Line => ({ key: nextKey(), lineNumber: null, ordDocId: null, orderNo: null, itemCode: null, itemName: null,
	itemType: null, orderRequired: false, description: '', pack: '', qty: '', unit: null, rate: '', amount: '', service: false, expenses: [],
	paper: blankPaper() });
export const toLine = (line: ServerLine): Line => ({ ...line, key: nextKey(), paper: line.paper ?? blankPaper() });

export function fromDocument(invoice: InvoiceDocument): Draft {
	return {
		header: { ...invoice.header }, lines: invoice.lines.map(toLine),
		headerExpenses: invoice.headerExpenses.map(row => ({ ...row })), terms: invoice.terms.map(row => ({ ...row })),
	};
}

export const picked = (line: Line) => Boolean(line.paper.reelFromDocId);
export const hasContent = (line: Line) => Boolean(line.itemCode || line.qty || line.rate || line.description || picked(line));
export const isService = (line: Line) => line.service || line.itemType === 'SV' || line.itemType === 'FT';

/** Calculate/save payload. Only inputs are sent; the server derives names, amounts, weights and structures. */
export function payload(draft: Draft, headerKeys: readonly string[], paperLines: boolean) {
	return {
		header: Object.fromEntries(headerKeys.map(key => [key, draft.header[key]?.trim() || null])),
		lines: draft.lines.filter(hasContent).map(line => ({
			lineNumber: line.lineNumber, ordDocId: line.ordDocId, itemCode: line.itemCode, description: line.description,
			pack: line.pack, qty: line.qty, rate: line.rate, amount: line.itemType === 'FT' ? line.amount : null,
			expenses: expenseInputs(line.expenses),
			paper: paperLines ? {
				bfCode: line.paper.bfCode, gsmCode: line.paper.gsmCode, size: line.paper.size, height: line.paper.height,
				sizeUnit: line.paper.sizeUnit, reelNo: line.paper.reelNo || null, reelFromDocId: line.paper.reelFromDocId,
				sheets: line.paper.sheets, reams: line.paper.reams, grain: line.paper.grain,
			} : null,
		})),
		headerExpenses: expenseInputs(draft.headerExpenses),
		excludedCostingHeads: (({ candidates, excluded }) => candidates.length ? excluded : null)(costingStructure(draft.headerExpenses)),
		templateHeaderStructure: Boolean(draft.templateHeader),
		headerAccounts: (draft.headerAccounts ?? []).map(selection => ({
			sNo: selection.sNo, account: selection.account,
			allocations: selection.allocations.map(split => ({ account: split.accountCode, amount: split.amount })),
		})),
		terms: termInputs(draft.terms),
	};
}

/**
 * Applies the server's calculation to an entered row. Derived values always come back; a picked reel or bundle also brings its
 * stock attributes (all of them when the form locks the picked row), and an empty weight takes the server's weight.
 */
export function mergeServerLine(line: Line, server: ServerLine, locksPickedRow: boolean): Line {
	const paper = server.paper;
	const fromStock = Boolean(paper?.reelFromDocId);
	return {
		...line, itemName: server.itemName, itemType: server.itemType, unit: server.unit, service: server.service,
		orderRequired: server.orderRequired, expenses: server.expenses,
		itemCode: fromStock ? server.itemCode : line.itemCode,
		amount: line.itemType === 'FT' && server.itemType === 'FT' ? line.amount : server.amount ?? '',
		qty: (fromStock && locksPickedRow) || !line.qty?.trim() ? server.qty ?? line.qty : line.qty,
		pack: fromStock && locksPickedRow ? server.pack ?? line.pack : line.pack,
		paper: !paper ? line.paper : fromStock
			? locksPickedRow ? { ...paper } : { ...line.paper, ...paper, size: line.paper.size || paper.size }
			: { ...line.paper, bfName: paper.bfName, gsmName: paper.gsmName, reamWeight: paper.reamWeight,
				calculatedWeight: paper.calculatedWeight, sizeCm: paper.sizeCm, sizeInch: paper.sizeInch },
	};
}
