import assert from 'node:assert/strict';
import test from 'node:test';
import { splitRailModules } from '../lib/navigation.ts';

const modules = ['Sales', 'Stores', 'Accounts', 'Payroll'];

test('all authorized modules stay in order when the last one fits', () => {
	assert.deepEqual(splitRailModules(modules, 6), { visible: modules, overflow: [] });
});

test('a short rail reserves a row for More without dropping or duplicating modules', () => {
	assert.deepEqual(splitRailModules(modules, 5), {
		visible: ['Sales', 'Stores'], overflow: ['Accounts', 'Payroll'],
	});
	assert.deepEqual(splitRailModules(modules, 3), { visible: [], overflow: modules });
});

test('no authorized modules means there is no overflow button', () => {
	assert.deepEqual(splitRailModules([], 0), { visible: [], overflow: [] });
});
