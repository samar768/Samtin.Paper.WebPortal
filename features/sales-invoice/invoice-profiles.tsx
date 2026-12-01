import type { DataRow } from '@/lib/poc-api';
import { lookupCell, numberCell, readCell, textCell, type CellContext, type LineColumn } from './InvoiceLineGrid';
import { isService, picked } from './invoice-model';

export type InvoiceProfileId = 'other' | 'reel' | 'sheet';

/** A header field beyond the shared invoice header, placed in a header section. */
export type ExtraHeaderField = {
	key: string; title: string; section: 'details' | 'dispatch'; kind: 'lookup' | 'number' | 'order';
	lookupId?: string; required?: boolean; lockedOnEdit?: boolean; labels?: Record<string, string>;
};

/** Per Windows form UI: what differs between FrmSaleInvoiceOther, FrmSaleInvoiceReel and FrmSaleInvoiceSheet. */
export type InvoiceProfileUi = {
	id: InvoiceProfileId; title: string; extraHeader: ExtraHeaderField[];
	/** Approved Other orders can be ticked to fill the items. */
	pendingOrders: boolean;
	/** Rows carry paper attributes (BF, GSM, size, reel or bundle). */
	paperLines: boolean;
	/** A bundle picked from stock locks the row except its rate (FHPGD_BundleNo). */
	locksPickedRow: boolean;
	/** Sale.SaleType a supplementary reference invoice must have. */
	referenceSaleType: string | null;
	countLabel: (header: DataRow) => string; quantityLabel: string;
	hint: (header: DataRow) => string; minWidth: (header: DataRow) => number;
	columns: (header: DataRow) => LineColumn[];
};

export const baseHeaderKeys = ['V_Type', 'V_Date', 'RecId', 'SerialNo', 'PartyCode', 'PartyAddress', 'SupplimentYN', 'RefInvNo', 'Transporter',
	'GIDocId', 'FormCode', 'Form31No', 'Excise', 'FromPlace', 'ToPlace', 'VehicleNo', 'Godown', 'Consignee', 'DeliveryAt', 'Through',
	'PolicyNo', 'GRNo', 'GRDate', 'PrepDate', 'PrepTime', 'RemDate', 'RemTime', 'Remark'] as const;

export const headerKeys = (profile: InvoiceProfileUi) => [...baseHeaderKeys, ...profile.extraHeader.map(field => field.key)];

const size = (value: string | null) => value && Number.isFinite(Number(value)) ? Number(value).toFixed(3) : value;
const whole = (value: string | null) => value && Number.isFinite(Number(value)) ? String(Math.trunc(Number(value))) : value;

// ----- columns shared by the forms -----
const orderColumn: LineColumn = { key: 'order', label: 'Order No.', width: 85, cell: c => readCell(c.line.orderNo) };
const descriptionColumn = (width: number): LineColumn => ({ key: 'description', label: 'Description', width,
	cell: c => textCell(c, 'Description', c.line.description ?? '', value => c.setLine({ description: value }), { maxLength: 100 }) });
const unitColumn: LineColumn = { key: 'unit', label: 'SKU', width: 55, cell: c => readCell(isService(c.line) ? '' : c.line.unit) };
const rateColumn = (): LineColumn => ({ key: 'rate', label: 'Rate', width: 100, align: 'right',
	cell: c => numberCell(c, 'Rate', isService(c.line) ? '' : c.line.rate, value => c.setLine({ rate: value }),
		{ locked: isService(c.line), path: `${c.path}.Rate` }) });
// Freight rows take the entered amount; every other amount is calculated.
const amountColumn: LineColumn = { key: 'amount', label: 'Amount', width: 110, align: 'right',
	cell: c => c.line.itemType === 'FT'
		? numberCell(c, 'Amount', c.line.amount, value => c.setLine({ amount: value }), { path: `${c.path}.Amount` })
		: readCell(c.line.amount, 'right') };
const itemColumn = (lookupId: string, width: number, lockedWhenPicked: boolean): LineColumn => ({
	key: 'item', label: 'Item', width, required: true,
	cell: c => lookupCell(c, lookupId, 'Item', c.line.itemCode,
		(code, name, cells) => c.setLine({ itemCode: code, itemName: name ?? null, unit: cells?.SKU ?? null, itemType: cells?.ItemType ?? null,
			service: false, expenses: [] }),
		{ locked: c.orderBased || Boolean(c.line.ordDocId) || lockedWhenPicked && picked(c.line), path: `${c.path}.ItemCode`,
			fallback: c.line.itemName, required: true }),
});
const paperLookup = (key: 'bf' | 'gsm', label: string, lookupId: string): LineColumn => ({
	key, label, width: 75,
	cell: c => isService(c.line) ? readCell('') : lookupCell(c, lookupId, label, c.line.paper[`${key}Code`],
		(code, name) => c.setPaper(key === 'bf' ? { bfCode: code, bfName: name ?? null } : { gsmCode: code, gsmName: name ?? null }),
		{ locked: picked(c.line) || Boolean(c.line.ordDocId), fallback: c.line.paper[`${key}Name`], path: `${c.path}.${key.toUpperCase()}` }),
});
const unitLookup = (lockPicked: boolean): LineColumn => ({ key: 'sizeUnit', label: 'Unit', width: 80,
	cell: c => isService(c.line) ? readCell('') : lookupCell(c, 'sip-size-units', 'Unit', c.line.paper.sizeUnit,
		code => c.setPaper({ sizeUnit: code }), { locked: lockPicked && picked(c.line), fallback: c.line.paper.sizeUnit, path: `${c.path}.SizeUnit` }) });
const paperNumber = (key: 'size' | 'height' | 'sheets' | 'reams', label: string, lockPicked: boolean, wholeNumber = false): LineColumn => ({
	key, label, width: 75, align: 'right',
	cell: c => isService(c.line) ? readCell('') : numberCell(c, label, c.line.paper[key], value => c.setPaper({ [key]: value }),
		{ locked: lockPicked && picked(c.line), path: `${c.path}.${key[0].toUpperCase()}${key.slice(1)}`, whole: wholeNumber }),
});
const weightColumn = (lockPicked: boolean): LineColumn => ({ key: 'weight', label: 'Weight', width: 95, align: 'right',
	cell: c => isService(c.line) ? readCell('') : numberCell(c, 'Weight', c.line.qty, value => c.setLine({ qty: value }),
		{ locked: lockPicked && picked(c.line), path: `${c.path}.Qty` }) });
const bundlesColumn = (lockPicked: boolean): LineColumn => ({ key: 'bundles', label: 'Bundles', width: 70, align: 'right',
	cell: c => isService(c.line) ? readCell('') : numberCell(c, 'Bundles', c.line.pack, value => c.setLine({ pack: value }),
		{ locked: lockPicked && picked(c.line), path: `${c.path}.Pack`, whole: true }) });

/** Windows Stk help: picking a reel/bundle fills the row from stock; clearing it leaves a fresh row. */
const stockColumn = (lookupId: string, label: string, filters: (c: CellContext) => Record<string, string | null | undefined>,
	cleared: (c: CellContext) => void): LineColumn => ({
	key: 'stock', label, width: 130,
	cell: c => isService(c.line) || c.line.ordDocId ? readCell(c.line.paper.reelNo) : lookupCell(c, lookupId, label,
		picked(c.line) ? `${c.line.paper.reelFromDocId}/${c.line.paper.reelNo}` : null,
		code => {
			if (!code) { c.setPaper({ reelFromDocId: null, reelNo: '' }); return; }
			const separator = code.indexOf('/');
			c.setPaper({ reelFromDocId: code.slice(0, separator), reelNo: code.slice(separator + 1) });
			cleared(c);
		},
		{ fallback: c.line.paper.reelNo, path: `${c.path}.ReelNo`, filters: picked(c.line) ? undefined : filters(c) }),
});

const other: InvoiceProfileUi = {
	id: 'other', title: 'Other', extraHeader: [], pendingOrders: true, paperLines: false, locksPickedRow: false, referenceSaleType: 'O',
	countLabel: () => 'Pack', quantityLabel: 'Qty', minWidth: () => 1100,
	hint: () => 'Amount is quantity × rate. Service lines take the policy percentage; freight lines take the entered amount.',
	columns: () => [orderColumn, itemColumn('sio-items', 220, false), descriptionColumn(170),
		{ key: 'pack', label: 'Pack', width: 80, align: 'right', cell: c => numberCell(c, 'Pack', isService(c.line) ? '' : c.line.pack,
			value => c.setLine({ pack: value }), { locked: isService(c.line), path: `${c.path}.Pack` }) },
		{ key: 'qty', label: 'Qty', width: 95, align: 'right', cell: c => numberCell(c, 'Qty', isService(c.line) ? '' : c.line.qty,
			value => c.setLine({ qty: value }), { locked: isService(c.line), path: `${c.path}.Qty` }) },
		{ ...unitColumn, label: 'Unit', width: 60 }, rateColumn(), amountColumn],
};

const sheetItemType = (header: DataRow) => header.SaleType === 'S';
const reel: InvoiceProfileUi = {
	id: 'reel', title: 'Reel', pendingOrders: false, paperLines: true, locksPickedRow: false, referenceSaleType: null,
	extraHeader: [
		{ key: 'SaleType', title: 'Item Type', section: 'details', kind: 'lookup', lookupId: 'sip-item-types', required: true, lockedOnEdit: true,
			labels: { P: 'Reel', S: 'Sheet' } },
		{ key: 'RefOrdDocId', title: 'Ref. Order', section: 'details', kind: 'order' },
		{ key: 'KantaWT', title: 'Kanta Wt.', section: 'dispatch', kind: 'number' },
	],
	countLabel: header => sheetItemType(header) ? 'Bundles' : 'Reels', quantityLabel: 'Weight',
	minWidth: header => sheetItemType(header) ? 1600 : 1530,
	hint: () => 'Pick a reel from stock or enter a fresh reel. Amount is weight × rate. Service lines take the policy percentage; freight lines take the entered amount.',
	columns: header => [orderColumn,
		stockColumn('sir-reels', 'Stock reel', c => ({ item: c.line.itemCode, bf: c.line.paper.bfCode, gsm: c.line.paper.gsmCode,
			size: size(c.line.paper.size), unit: c.line.paper.sizeUnit }), c => c.setLine({ qty: '' })),
		{ key: 'reelNo', label: 'Reel No.', width: 90, cell: c => picked(c.line) || !c.capabilities.manualReelNo || isService(c.line)
			? readCell(c.line.paper.reelNo)
			: textCell(c, 'Reel No.', c.line.paper.reelNo ?? '', value => c.setPaper({ reelNo: value }), { maxLength: 18, path: `${c.path}.ReelNo` }) },
		itemColumn('sir-items', 200, true), paperLookup('bf', 'BF', 'sip-bf'), paperLookup('gsm', 'GSM', 'sip-gsm'),
		paperNumber('size', 'Size', false), unitLookup(true), ...(sheetItemType(header) ? [bundlesColumn(false)] : []),
		weightColumn(false), unitColumn, rateColumn(), amountColumn, descriptionColumn(150)],
};

const grainLabels: Record<string, string> = { S: 'Short', L: 'Long' };
const sheet: InvoiceProfileUi = {
	id: 'sheet', title: 'Sheet', pendingOrders: false, paperLines: true, locksPickedRow: true, referenceSaleType: 'S',
	extraHeader: [
		{ key: 'RefOrdDocId', title: 'Ref. Order', section: 'details', kind: 'order' },
		{ key: 'KantaWT', title: 'Kanta Wt.', section: 'dispatch', kind: 'number' },
	],
	countLabel: () => 'Bundles', quantityLabel: 'Weight', minWidth: () => 2000,
	hint: () => 'Pick a bundle from stock or enter sheets. Ream weight = GSM × width × height × sheets ÷ sheet conversion; weight defaults to ream weight × reams × bundles; amount = weight × rate.',
	columns: () => [orderColumn,
		stockColumn('sis-bundles', 'Stock bundle', c => ({ item: c.line.itemCode, gsm: c.line.paper.gsmCode, width: size(c.line.paper.size),
			height: size(c.line.paper.height), unit: c.line.paper.sizeUnit, sheets: whole(c.line.paper.sheets), reams: whole(c.line.paper.reams) }),
			c => c.setLine({ qty: '', pack: '' })),
		itemColumn('sis-items', 190, true), paperLookup('gsm', 'GSM', 'sip-gsm'), paperNumber('size', 'Width', true),
		paperNumber('height', 'Height', true), unitLookup(true), paperNumber('sheets', 'Sheets', true, true),
		{ key: 'reamWeight', label: 'Ream Wt.', width: 80, align: 'right', cell: c => readCell(c.line.paper.reamWeight, 'right') },
		paperNumber('reams', 'Reams', true, true), bundlesColumn(true), weightColumn(true),
		{ key: 'calculated', label: 'Calc. Wt.', width: 90, align: 'right', cell: c => readCell(c.line.paper.calculatedWeight, 'right') },
		unitColumn, rateColumn(), { ...amountColumn, cell: c => readCell(c.line.amount, 'right') },
		{ key: 'grain', label: 'Grain', width: 85, cell: c => lookupCell(c, 'sip-grains', 'Grain', c.line.paper.grain,
			code => c.setPaper({ grain: code }), { locked: picked(c.line), fallback: grainLabels[c.line.paper.grain ?? ''] ?? c.line.paper.grain,
				path: `${c.path}.Grain` }) },
		descriptionColumn(140)],
};

export const invoiceProfiles: Record<InvoiceProfileId, InvoiceProfileUi> = { other, reel, sheet };
export const isEntryProfile = (value: string): value is InvoiceProfileId => value in invoiceProfiles;
