export type ListingSelection = { all: boolean; ids: ReadonlySet<string> };

export const emptySelection: ListingSelection = { all: false, ids: new Set() };

export function isListingRowSelected(selection: ListingSelection, id: string) {
	return selection.all !== selection.ids.has(id);
}

export function toggleListingRow(selection: ListingSelection, id: string): ListingSelection {
	const ids = new Set(selection.ids);
	if (ids.has(id)) ids.delete(id);
	else ids.add(id);
	return { all: selection.all, ids };
}

export function listingCsv(rows: readonly (readonly string[])[]) {
	return rows.map(row => row.map(value => {
		const safe = /^\s*[=+@\-\t\r\n]/u.test(value) && !/^-?\d+(\.\d+)?$/u.test(value)
			? `'${value}` : value;
		return `"${safe.replaceAll('"', '""')}"`;
	}).join(',')).join('\r\n');
}
