import { test } from 'node:test';
import assert from 'node:assert/strict';
import { salesInvoiceHref, salesInvoiceView } from '../lib/sales-invoice-route.ts';

function view(href) {
	const url = new URL(href, 'http://localhost');
	return salesInvoiceView(url.pathname, url.searchParams);
}

test('invoice record tabs round-trip document IDs without losing the authorized profile', () => {
	const id = 'SO 12&34/5';
	const general = view(salesInvoiceHref('general', { id }));
	assert.equal(general.kind, 'record');
	assert.equal(general.id, id);
	assert.equal(general.listHref, salesInvoiceHref('general'));
	assert.notEqual(general.key, view(salesInvoiceHref('other', { id })).key);
});

test('draft tabs use separate profile identities and are not recognized for Reel or Sheet', () => {
	const draft = crypto.randomUUID();
	const general = view(salesInvoiceHref('general', { draft }));
	assert.equal(general.kind, 'draft');
	const other = view(salesInvoiceHref('other', { draft }));
	assert.equal(other.kind, 'draft');
	assert.equal(other.draftProfile, 'other');
	assert.notEqual(general.key, other.key);
	assert.notEqual(general.key, view(salesInvoiceHref('general', { draft: crypto.randomUUID() })).key);
	assert.equal(view(salesInvoiceHref('reel', { draft })).kind, 'invalid');
	assert.equal(view(`${salesInvoiceHref('general', { draft })}&invoice=123`).kind, 'invalid');
	assert.equal(view(salesInvoiceHref('reel')).kind, 'list');
	assert.equal(view('/dashboard/sale-order').kind, 'outside');
});
