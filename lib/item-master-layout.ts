import type { DataRow, Field } from './poc-api';
import type { NumericInputFormat } from './numeric-input';

export const itemQuickFields = ['Name', 'ItemGroup', 'SKU', 'TarrifSHNo', 'LotNoYN'] as const;

export const itemSections = [
	{ id: 'details', label: 'Details', fields: ['ManualCode', 'Name', 'DispName', 'ItemDesc', 'ItemGroup', 'ItemType', 'ActiveYN'] },
	{ id: 'inventory', label: 'Inventory & Units', fields: ['SKU', 'SecondryUnit', 'ConversionRate', 'MinStock', 'MaxStock', 'ReOrder', 'LotNoYN'] },
	{ id: 'tax', label: 'Tax', fields: ['TarrifSHNo', 'VatCode'] },
	{ id: 'purchasing', label: 'Purchasing', fields: ['LRate'] },
	{ id: 'paper', label: 'Paper Details', fields: ['ItemID', 'Varity', 'GSM', 'SizeWidth', 'SizeLength', 'Grain', 'Sheets', 'RimWeight'] },
] as const;

export function itemSectionFor(field: string) {
	return itemSections.find(section => section.fields.some(key => key === field))?.id;
}

export function itemNumericFormat(field: Pick<Field, 'key' | 'length'>): NumericInputFormat | undefined {
	if (['SizeWidth', 'SizeLength', 'Sheets', 'RimWeight'].includes(field.key))
		return { signed: false, maxLength: field.length };
	if (['ConversionRate', 'MinStock', 'MaxStock', 'ReOrder', 'LRate'].includes(field.key))
		return { signed: false };
}

export function missingItemField(fields: readonly Field[], values: DataRow, existing?: DataRow) {
	return fields.find(field => field.writable && field.required && !values[field.key]?.trim() &&
		(!existing || values[field.key] !== existing[field.key]));
}
