import assert from 'node:assert/strict';
import test from 'node:test';
import {
	accountEditable, applyCostingExclusions, costingStructure, effectiveAllocations, expenseAmountTotal, splitProblem, splitRemaining,
} from '../lib/expense-structure.ts';

test('costing exclusion rewrites only the landed-value formula and can be undone', () => {
	const rows = [
		{ ExpCode: 'G', ExpShortCode: 'G', ExpType: 'A', FormulaString: '[G]' },
		{ ExpCode: 'FRT', ExpShortCode: 'FRT', ExpType: 'A', FormulaString: '' },
		{ ExpCode: 'INV', ExpShortCode: 'INV', CalLValOn: 'Y', FormulaString: '[G]+[FRT]' },
	];
	const excluded = applyCostingExclusions(rows, ['FRT']);
	assert.equal(excluded[2].FormulaString, '[G]+[FRT] - ([FRT])');
	assert.deepEqual(costingStructure(excluded).excluded, ['FRT']);
	assert.equal(applyCostingExclusions(excluded, [])[2].FormulaString, '[G]+[FRT]');
	assert.equal(excluded[0], rows[0]);
	assert.equal(applyCostingExclusions(rows.slice(0, 2), ['FRT'])[1], rows[1]);
});

test('costing only offers addition heads preceding the configured landed-value rule', () => {
	const addition = { ExpCode: 'freight', ExpShortCode: 'FREIGHT', ExpType: ' a ' };
	const rows = [
		{ ExpCode: 'disc', ExpShortCode: 'DISC', ExpType: 'D' },
		addition,
		{ CalLValOn: ' y ', ExcludeFormula: ' - ([freight])' },
		{ ExpCode: 'late', ExpShortCode: 'LATE', ExpType: 'A' },
	];
	assert.deepEqual(costingStructure(rows), { candidates: [addition], excluded: ['freight'] });
	assert.deepEqual(costingStructure([addition]), { candidates: [], excluded: [] });
});

test('expense totals sum signed values before rounding and reject malformed amounts', () => {
	assert.equal(expenseAmountTotal([{ Amount: '0.004' }, { Amount: '0.004' }]), '0.01');
	assert.equal(expenseAmountTotal([{ Amount: '10000000000000000.005' }, { Amount: '-1e16' }]), '0.01');
	assert.equal(expenseAmountTotal([{ Amount: '-2.125' }]), '-2.13');
	assert.equal(expenseAmountTotal([{ Amount: 'not an amount' }]), 'Unavailable');
});

test('accounts are editable only for a posted head whose configuration does not lock them', () => {
	assert.equal(accountEditable({ DrCr: 'C', AcEditable: 'Y' }), true);
	assert.equal(accountEditable({ DrCr: 'D', AcEditable: null }), true);
	assert.equal(accountEditable({ DrCr: 'C', AcEditable: ' n' }), false);
	assert.equal(accountEditable({ DrCr: '', AcEditable: 'Y' }), false);
});

test('an account split must be full or empty with an account and amount on every used row', () => {
	const split = (accountCode, amount) => ({ accountCode, accountName: null, amount });
	assert.equal(splitRemaining('100.005', [split('A', '50')]), '50.01');
	assert.equal(splitProblem('100', [split('A', '60'), split('B', '40')]), null);
	assert.equal(splitProblem('100', [split(null, '')]), null);
	assert.equal(splitProblem('100', [split('A', '60')]), 'Split the full amount.');
	assert.equal(splitProblem('100', [split(null, '100')]), 'Select the account of each split row.');
	assert.equal(splitProblem('100', [split('A', '100'), split('B', '0')]), 'Enter the amount of each split row.');
	assert.equal(splitProblem('100', [split('A', 'x')]), 'Enter each split amount as a number.');
});

test('a chosen split replaces only its own head’s saved splits', () => {
	const rows = [{ SNo: '1', ExpCode: 'G' }, { SNo: '4', ExpCode: 'CGST' }];
	const saved = [{ expenseCode: 'G', accountCode: 'HO5', accountName: null, amount: '10' },
		{ expenseCode: 'cgst', accountCode: 'HO14', accountName: null, amount: '9' }];
	const chosen = [{ sNo: '4', account: 'HO14', accountName: null, allocations: [{ accountCode: 'HO15', accountName: 'Freight', amount: '9' }] }];
	assert.deepEqual(effectiveAllocations(rows, saved, chosen), [saved[0],
		{ expenseCode: 'CGST', accountCode: 'HO15', accountName: 'Freight', amount: '9' }]);
	assert.deepEqual(effectiveAllocations(rows, saved, [{ ...chosen[0], allocations: [] }]), [saved[0]]);
});
