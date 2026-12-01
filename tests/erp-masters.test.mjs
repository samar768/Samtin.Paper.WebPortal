import { test } from 'node:test';
import assert from 'node:assert/strict';
import { masterSavePayload } from '../lib/master-draft.ts';
import { itemNumericFormat, itemQuickFields, itemSectionFor, missingItemField } from '../lib/item-master-layout.ts';
import { acceptsNumericDraft } from '../lib/numeric-input.ts';

test('master projection supports approved new fields without sending generated keys or actor details', () => {
	const form = {
		definition: { version: 'revision-2', fields: [{ key: 'Name', writable: true }, { key: 'Note', writable: true }] },
		record: { id: 'HO42', version: 'row-version', recordInfo: { createdBy: 'SA' } },
	};
	const result = masterSavePayload(form, { Name: 'Display description', Note: 'extra', Code: 'forged', U_Name: 'forged' }, 'command');
	assert.deepEqual(result, {
		metadataVersion: 'revision-2', version: 'row-version', idempotencyKey: 'command',
		values: { Name: 'Display description', Note: 'extra' },
	});
});

test('new-master values preserve explicit nulls and lossless decimals and have no record version', () => {
	const result = masterSavePayload({
		definition: { version: 'schema', fields: [{ key: 'Name', writable: true }, { key: 'Measure', writable: true }, { key: 'Note', writable: true }] },
		record: null,
	}, { Name: 'New master', Measure: '123456789.12345678', Note: null }, 'command');
	assert.equal(result.version, null);
	assert.deepEqual(result.values, { Name: 'New master', Measure: '123456789.12345678', Note: null });
});

test('a quick item draft can accept paper details without losing the values already entered', () => {
	const draft = { Name: 'Paper A', ItemGroup: 'HO7', SKU: 'KG', TarrifSHNo: 'HO1', LotNoYN: 'N' };
	const fields = [...itemQuickFields, 'GSM', 'SizeWidth', 'ItemID'].map(key => ({
		key, writable: key !== 'ItemID', required: itemQuickFields.includes(key),
	}));
	assert.equal(missingItemField(fields, draft), undefined);
	const result = masterSavePayload({ definition: { version: 'item', fields }, record: null },
		{ ...draft, GSM: 'HO80', SizeWidth: '1200', ItemID: 'forged' }, 'command');
	for (const [key, value] of Object.entries(draft)) assert.equal(result.values[key], value);
	assert.equal(result.values.GSM, 'HO80');
	assert.equal(result.values.ItemID, undefined);
});

test('item validation surfaces a missing cross-tab field without blocking an untouched legacy value', () => {
	const fields = [
		{ key: 'Name', writable: true, required: true },
		{ key: 'SKU', writable: false, required: true },
		{ key: 'TarrifSHNo', writable: true, required: true },
	];
	const existing = { Name: 'Existing', SKU: null, TarrifSHNo: null };
	assert.equal(missingItemField(fields, { ...existing, Name: 'Edited' }, existing), undefined);
	const cleared = missingItemField(fields, { ...existing, TarrifSHNo: '  ' }, existing);
	assert.equal(itemSectionFor(cleared?.key), 'tax');
});

test('decimal inputs accept lossless drafts and reject invalid typing or pasted values', () => {
	for (const value of ['', '-', '.5', '12.', '123456789.123456780', '-12.50'])
		assert.ok(acceptsNumericDraft(value, { decimal: true }), value);
	for (const value of ['12kg', '1e3', '1.2.3', '1,200', '12\n', '1-2'])
		assert.ok(!acceptsNumericDraft(value, { decimal: true }), value);
	assert.ok(!acceptsNumericDraft('12.5'));
	assert.ok(!acceptsNumericDraft('-1', { decimal: true, signed: false }));
});

test('paper fields accept bounded digits without treating item codes or descriptions as numbers', () => {
	const weight = itemNumericFormat({ key: 'RimWeight', length: 3 });
	assert.ok(weight);
	assert.ok(acceptsNumericDraft('020', weight));
	for (const value of ['0200', '2.0', 'A20', '-20'])
		assert.ok(!acceptsNumericDraft(value, weight), value);
	for (const key of ['ManualCode', 'Name', 'ItemDesc'])
		assert.equal(itemNumericFormat({ key, length: 20 }), undefined);
});
