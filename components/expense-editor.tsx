'use client';

import { useId, useRef, useState } from 'react';
import { Info, Plus, Trash2 } from 'lucide-react';
import { Dialog, DialogClose, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuSeparator, DropdownMenuTrigger } from '@/components/ui/dropdown-menu';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { ErpLookup } from '@/components/erp-lookup';
import {
	accountEditable, applyCostingExclusions, costingStructure, expenseAmountTotal, expenseSide, splitProblem, splitRemaining,
	type AccountSplit, type HeaderAccountSelection,
} from '@/lib/expense-structure';
import type { ExpenseAllocation } from '@/lib/poc-api';

type ExpenseRow = Record<string, string | null>;

function expenseDetails(row: ExpenseRow, rows: ExpenseRow[]) {
	const side = expenseSide(row);
	const contra = row.ContraExp?.trim();
	const matches = contra ? rows.filter(candidate => candidate.ExpShortCode?.trim().toUpperCase() === contra.toUpperCase()) : [];
	const contraAccount = matches.length === 1 ? matches[0].Account?.trim() : undefined;
	const split = row.MA_YN?.trim().toUpperCase() === 'Y';
	const target = (field: string | null | undefined) => field?.trim()
		? [row.TableName?.trim(), field.trim()].filter(Boolean).join('.') : 'Not mapped';

	return [
		['Expense code', row.ExpShortCode?.trim() || row.ExpCode?.trim() || 'Not configured'],
		['Debit / credit', side === 'D' ? 'Debit' : side === 'C' ? 'Credit' : side ? `Unrecognized (${side})` : 'Not configured'],
		['Account code', split ? 'Multiple accounts' : row.Account?.trim() || 'Not configured'],
		['Contra expense', contra || 'Not configured'],
		...(contra ? [['Contra account code', matches.length > 1 ? 'Ambiguous contra expense' :
			matches.length === 0 ? 'Contra expense not found' : contraAccount || 'Not configured']] : []),
		['Calculation formula', row.FormulaString?.trim() || 'Not configured'],
		['Percent / value target', target(row.Per_SaveIn)],
		['Amount target', target(row.Amt_SaveIn)],
	];
}

type HeaderActions = {
	/** Reload the voucher's configured heads (Windows "Refresh"); omitted when the screen cannot reload them. */
	onRefresh?: () => void;
	/** Server-side exclusion; when omitted the editor applies the exclusion to the rows itself. */
	onExclude?: (codes: string[]) => Promise<void>;
	allocations?: ExpenseAllocation[];
	/**
	 * Posting-account selection in Show (Windows FrmStructure and its A/c's split, FrmStructureMA). The host supplies its configured
	 * account lookup and commits the changed heads; without it, or while disabled, Show is read-only.
	 */
	accounts?: { lookupId: string; onApply: (selections: HeaderAccountSelection[]) => void };
};

type AccountDraft = Record<string, Omit<HeaderAccountSelection, 'sNo'>>;

export function ExpenseEditor({ rows, calculatedRows, disabled, onChange, errors = {}, path, onEdit, label = 'Expenses', headerActions }: {
	rows: ExpenseRow[]; disabled: boolean; onChange: (rows: ExpenseRow[]) => void;
	calculatedRows?: ExpenseRow[];
	errors?: Record<string, string>; path?: string; onEdit?: (path: string) => void; label?: string; headerActions?: HeaderActions;
}) {
	const id = useId();
	// Header structures (ExpenseDet/SPExpense) carry debit/credit; line structures do not. The Windows header menu is native to them.
	const structured = Boolean(headerActions) || rows.some(row => 'DrCr' in row || 'DRCR' in row);
	const [detailsKey, setDetailsKey] = useState<string | null>(null);
	const detailsTrigger = useRef<HTMLButtonElement | null>(null);
	const accountTrigger = useRef<HTMLButtonElement | null>(null);
	const detailsRow = detailsKey === null ? undefined : rows.find(row => row.SNo === detailsKey);
	const [menuKey, setMenuKey] = useState<string | null>(null);
	const [structure, setStructure] = useState<'show' | 'costing' | null>(null);
	const [selected, setSelected] = useState<string[]>([]);
	const [applying, setApplying] = useState(false);
	const [failure, setFailure] = useState('');
	const costing = costingStructure(rows);
	const accounts = !disabled ? headerActions?.accounts : undefined;
	const [accountDraft, setAccountDraft] = useState<AccountDraft>({});
	const [splitKey, setSplitKey] = useState<string | null>(null);
	const [splitRows, setSplitRows] = useState<AccountSplit[]>([]);
	const [splitFailure, setSplitFailure] = useState('');
	const splitTrigger = useRef<HTMLButtonElement | null>(null);
	const splitHead = splitKey === null ? undefined : rows.find(row => row.SNo === splitKey);
	function savedAccount(row: ExpenseRow): Omit<HeaderAccountSelection, 'sNo'> {
		const code = row.ExpCode?.trim().toUpperCase();
		return {
			account: row.Account?.trim() || null, accountName: row.AccountName?.trim() || null,
			allocations: (headerActions?.allocations ?? []).filter(allocation => allocation.expenseCode.trim().toUpperCase() === code)
				.map(allocation => ({ accountCode: allocation.accountCode.trim() || null, accountName: allocation.accountName,
					amount: allocation.amount ?? '0' })),
		};
	}
	const accountOf = (row: ExpenseRow) => accountDraft[row.SNo ?? ''] ?? savedAccount(row);
	function openStructure(mode: 'show' | 'costing') {
		setSelected(costing.excluded);
		setFailure('');
		setAccountDraft({});
		setStructure(mode);
	}
	function changeAccount(row: ExpenseRow, values: Partial<Omit<HeaderAccountSelection, 'sNo'>>) {
		setAccountDraft(current => ({ ...current, [row.SNo!]: { ...accountOf(row), ...values } }));
	}
	function openSplit(row: ExpenseRow, trigger: HTMLButtonElement) {
		splitTrigger.current = trigger;
		const existing = accountOf(row).allocations;
		setSplitRows(existing.length ? existing.map(split => ({ ...split })) : [{ accountCode: null, accountName: null, amount: '' }]);
		setSplitFailure('');
		setSplitKey(row.SNo);
	}
	function applySplit() {
		if (!splitHead) return;
		const problem = splitProblem(splitHead.Amount, splitRows);
		if (problem) { setSplitFailure(problem); return; }
		changeAccount(splitHead, { allocations: splitRows.filter(split => split.accountCode || split.amount.trim()) });
		setSplitKey(null);
	}
	function applyAccounts() {
		if (!accounts) return;
		const changed = rows.flatMap(row => {
			const next = accountDraft[row.SNo ?? ''];
			if (!next || !row.SNo) return [];
			const saved = savedAccount(row);
			const same = next.account === saved.account && JSON.stringify(next.allocations.map(split => [split.accountCode, split.amount])) ===
				JSON.stringify(saved.allocations.map(split => [split.accountCode, split.amount]));
			return same ? [] : [{ sNo: row.SNo, ...next }];
		});
		if (changed.length) accounts.onApply(changed);
		setStructure(null);
	}
	async function applyExclusions() {
		if (!structured || disabled || applying) return;
		setApplying(true);
		setFailure('');
		try {
			if (headerActions?.onExclude) await headerActions.onExclude(selected);
			else onChange(applyCostingExclusions(rows, selected));
			setStructure(null);
		} catch (error) {
			setFailure(error instanceof Error ? error.message : 'Unable to apply the costing exclusions.');
		} finally {
			setApplying(false);
		}
	}
	function restoreFocus(event: Event) {
		if (detailsTrigger.current?.isConnected) {
			event.preventDefault();
			detailsTrigger.current.focus();
		}
	}
	return <div className="overflow-x-auto rounded-md border border-slate-200">
		<table aria-label={label} className="w-full min-w-[280px] table-fixed text-xs">
			<colgroup><col /><col className="w-20 sm:w-24" /><col className="w-28 sm:w-32" /></colgroup>
			<thead className="border-b border-slate-200 bg-slate-50 text-[10px] font-medium text-slate-500">
				<tr><th scope="col" className="px-3 py-2 text-left">Expense</th>
					<th scope="col" className="px-2 py-2 text-right">Percent / value</th>
					<th scope="col" className="px-2 py-2 text-right">Amount</th></tr>
			</thead>
			<tbody>{rows.map((row, index) => <tr key={row.SNo} className="border-b border-slate-100 last:border-b-0 hover:bg-slate-50/50"
				onContextMenu={structured ? event => {
					event.preventDefault();
					event.stopPropagation();
					detailsTrigger.current = event.currentTarget.querySelector<HTMLButtonElement>('th button');
					setMenuKey(row.SNo);
				} : undefined}>
				<th scope="row" className="break-words px-3 py-2 text-left align-top font-medium text-slate-700">
					{structured ? <DropdownMenu modal={false} open={menuKey === row.SNo} onOpenChange={open => setMenuKey(open ? row.SNo : null)}>
						<DropdownMenuTrigger asChild>
							<button type="button" aria-label={`Expense actions: ${row.Label ?? row.ExpShortCode}`}
								className="inline-flex max-w-full items-start gap-1 rounded-sm text-left hover:underline focus-visible:outline-2 focus-visible:outline-offset-2"
								onPointerDown={event => { detailsTrigger.current = event.currentTarget; }}
								onKeyDown={event => {
									detailsTrigger.current = event.currentTarget;
									if (event.key === 'ContextMenu' || (event.shiftKey && event.key === 'F10')) {
										event.preventDefault();
										setMenuKey(row.SNo);
									}
								}}>
								<span className="min-w-0 break-words">{row.Label ?? row.ExpShortCode}</span>
								<Info className="mt-0.5 size-3 shrink-0 text-slate-500" aria-hidden="true" />
							</button>
						</DropdownMenuTrigger>
						<DropdownMenuContent align="start" onCloseAutoFocus={event => {
							if (structure) event.preventDefault();
							else restoreFocus(event);
						}}>
							<DropdownMenuItem disabled={disabled || !headerActions?.onRefresh} onSelect={() => headerActions?.onRefresh?.()}>Refresh</DropdownMenuItem>
							<DropdownMenuSeparator />
							<DropdownMenuItem onSelect={() => openStructure('costing')}>Exclude From Costing</DropdownMenuItem>
							<DropdownMenuItem onSelect={() => openStructure('show')}>Show</DropdownMenuItem>
						</DropdownMenuContent>
					</DropdownMenu> : <button type="button" aria-haspopup="dialog" aria-label={`Expense details: ${row.Label ?? row.ExpShortCode}`}
						className="inline-flex max-w-full items-start gap-1 rounded-sm text-left hover:underline focus-visible:outline-2 focus-visible:outline-offset-2"
						onClick={event => {
							detailsTrigger.current = event.currentTarget;
							setDetailsKey(row.SNo);
						}}
						onContextMenu={event => {
							event.preventDefault();
							event.stopPropagation();
							detailsTrigger.current = event.currentTarget;
							setDetailsKey(row.SNo);
						}}>
						<span className="min-w-0 break-words">{row.Label ?? row.ExpShortCode}</span>
						<Info className="mt-0.5 size-3 shrink-0 text-slate-500" aria-hidden="true" />
					</button>}
				</th>
				{(['Per', 'Amount'] as const).map(key => {
					const validationPath = path ? `${path}[${index}].${key}` : undefined;
					const error = validationPath ? errors[validationPath] : undefined;
					const editable = row[key === 'Per' ? 'PerEditable' : 'AmtEditable'] === 'Y';
					const calculated = key === 'Amount' ? calculatedRows?.find(candidate => candidate.SNo === row.SNo)?.Amount : undefined;
					return <td key={key} className="px-2 py-1 align-top">
						<Input aria-label={`${row.Label ?? row.ExpShortCode} ${key}`} inputMode="decimal"
							aria-invalid={Boolean(error)} data-validation-path={validationPath}
							aria-describedby={error ? `${id}-${index}-${key}` : undefined}
							className="h-7 rounded-sm border-slate-200 bg-white px-2 text-right text-xs tabular-nums shadow-none disabled:bg-slate-50 disabled:text-slate-600 disabled:opacity-100 md:text-xs"
							value={(!editable ? calculated : undefined) ?? row[key] ?? '0'} disabled={disabled || !editable}
							onChange={event => {
								if (validationPath) onEdit?.(validationPath);
								onChange(rows.map((item, position) => position === index ? { ...item, [key]: event.target.value } : item));
							}} />
						{error && <p id={`${id}-${index}-${key}`} className="mt-1 break-words text-[10px] text-red-700">{error}</p>}
						{editable && calculated != null && calculated !== row[key] &&
							<p className="text-right text-[10px] text-slate-600">Calculated: {calculated}</p>}
					</td>;
				})}
			</tr>)}</tbody>
		</table>
		{!rows.length && <p className="px-3 py-4 text-xs text-slate-500">No expenses configured.</p>}
		<Dialog open={detailsRow !== undefined} onOpenChange={open => { if (!open) setDetailsKey(null); }}>
			<DialogContent onCloseAutoFocus={event => {
				if (!structure) restoreFocus(event);
				else if (accountTrigger.current?.isConnected) {
					event.preventDefault();
					accountTrigger.current.focus();
				}
			}}>
				<DialogHeader>
					<DialogTitle>Expense details: {detailsRow?.Label ?? detailsRow?.ExpShortCode}</DialogTitle>
					<DialogDescription>Configured rules only. This does not show posted ledger entries or change the transaction.</DialogDescription>
				</DialogHeader>
				{detailsRow && <dl className="grid max-h-[55vh] grid-cols-[minmax(0,2fr)_minmax(0,3fr)] gap-x-3 gap-y-2 overflow-auto text-sm">
					{expenseDetails(detailsRow, rows).map(([field, value]) => <div key={field} className="contents">
						<dt className="text-muted-foreground">{field}</dt>
						<dd className="break-words font-medium">{value}</dd>
					</div>)}
				</dl>}
				{detailsRow && structured && <div className="max-h-[22vh] overflow-auto text-sm">
					{(() => {
						const allocations = headerActions?.allocations?.filter(allocation =>
							allocation.expenseCode.trim().toUpperCase() === detailsRow.ExpCode?.trim().toUpperCase()) ?? [];
						if (!allocations.length) return <p className="text-muted-foreground">No saved account splits.</p>;
						return <ul aria-label="Saved account splits">{allocations.map((allocation, index) =>
							<li className="flex justify-between gap-2" key={index}><span>{allocation.accountName
								? `${allocation.accountName} (${allocation.accountCode})` : allocation.accountCode}</span>
								<span className="tabular-nums">{allocation.amount ?? 'Unavailable'}</span></li>)}</ul>;
					})()}
				</div>}
			</DialogContent>
		</Dialog>
		<Dialog open={structure !== null} onOpenChange={open => { if (!open && !applying) setStructure(null); }}>
			<DialogContent className="sm:max-w-3xl" onCloseAutoFocus={restoreFocus}>
				<DialogHeader>
					<DialogTitle>{structure === 'costing' ? 'Exclude From Costing' : 'Structure Header'}</DialogTitle>
					<DialogDescription>{structure === 'costing'
						? 'Select configured additions to exclude from landed value. This does not change tax rates or post to the ledger.'
						: 'All configured expense heads for this voucher. Debit and credit are structure totals, not posted ledger entries.'}</DialogDescription>
				</DialogHeader>
				{structure === 'costing' ? <>
					{costing.candidates.length === 0 ? <p className="text-sm text-muted-foreground">No eligible expense heads are configured for costing exclusions.</p>
						: <div className="max-h-[50vh] overflow-auto">
							{costing.candidates.map(row => {
								const code = row.ExpCode!.trim();
								return <label key={code} className="flex items-center gap-3 border-b p-2 text-sm">
									<input type="checkbox" checked={selected.includes(code)} disabled={disabled || applying}
										onChange={event => setSelected(previous => event.target.checked
											? [...previous, code] : previous.filter(value => value !== code))} />
									<span className="flex-1">{row.Label ?? row.ExpShortCode}</span>
									<span className="tabular-nums">{row.Amount}</span>
								</label>;
							})}
						</div>}
					<p className="text-sm">Excluded amount: <strong>{expenseAmountTotal(costing.candidates.filter(row => selected.includes(row.ExpCode!.trim())))}</strong></p>
					{failure && <p role="alert" className="text-sm text-destructive">{failure}</p>}
				</> : <>
					<div className="max-h-[55vh] overflow-auto rounded-md border">
						<table aria-label="Header expense structure" className="w-full min-w-[32rem] text-sm">
							<thead className="sticky top-0 bg-slate-50 text-left"><tr>
								<th className="p-2">Heads</th><th className="p-2 text-right">At Rate</th><th className="p-2 text-right">Amount</th>
								<th className="p-2">Account</th><th className="p-2">A/c&apos;s</th>
							</tr></thead>
							<tbody>{rows.map(row => {
								const head = row.Label ?? row.ExpShortCode;
								const current = accountOf(row);
								const editable = Boolean(accounts) && accountEditable(row);
								const side = expenseSide(row) === 'D' ? 'Debit' : expenseSide(row) === 'C' ? 'Credit' : '';
								return <tr key={row.SNo} className="border-t align-top">
									<th scope="row" className="p-2 text-left font-medium">{head}</th>
									<td className="p-2 text-right tabular-nums">{row.Per}</td>
									<td className="p-2 text-right tabular-nums">{row.Amount}</td>
									<td className="min-w-56 p-2">
										{editable && accounts ? <ErpLookup id={`${id}-account-${row.SNo}`} lookupId={accounts.lookupId}
											label={`Account for ${head}`} value={current.account} fallbackLabel={current.accountName ?? undefined}
											disabled={false} required={false}
											onChange={(code, name) => changeAccount(row, { account: code, accountName: code ? name ?? null : null })} />
											: <span>{current.accountName || current.account || '—'}</span>}
										{side && <span className="text-xs text-slate-500"> · {side}</span>}
										{current.allocations.length > 0 && <span className="block text-xs text-slate-500">
											Split across {current.allocations.length} account{current.allocations.length === 1 ? '' : 's'}</span>}
									</td>
									<td className="p-2"><div className="flex flex-wrap gap-1">
										{editable && <Button type="button" variant="outline" size="sm" aria-label={`Split accounts: ${head}`}
											onClick={event => openSplit(row, event.currentTarget)}>Split</Button>}
										<Button type="button" variant="outline" size="sm"
											onClick={event => {
												accountTrigger.current = event.currentTarget;
												setDetailsKey(row.SNo);
											}} aria-label={`Accounts: ${head}`}>Details</Button>
									</div></td>
								</tr>;
							})}</tbody>
						</table>
					</div>
					<div className="flex flex-wrap gap-5 rounded bg-slate-50 p-2 text-sm tabular-nums" aria-label="Structure totals">
						<span>Debit: <strong>{expenseAmountTotal(rows.filter(row => expenseSide(row) === 'D'))}</strong></span>
						<span>Credit: <strong>{expenseAmountTotal(rows.filter(row => expenseSide(row) === 'C'))}</strong></span>
					</div>
				</>}
				<DialogFooter>
					<DialogClose asChild><Button type="button" variant="outline" disabled={applying}>{!disabled && (structure === 'costing' ||
						structure === 'show' && accounts && rows.some(accountEditable)) ? 'Cancel' : 'Close'}</Button></DialogClose>
					{structure === 'costing' && !disabled && costing.candidates.length > 0 &&
						<Button type="button" onClick={() => void applyExclusions()} disabled={applying}>Apply to draft</Button>}
					{structure === 'show' && accounts && rows.some(accountEditable) &&
						<Button type="button" onClick={applyAccounts}>Apply to draft</Button>}
				</DialogFooter>
			</DialogContent>
		</Dialog>
		<Dialog open={splitHead !== undefined} onOpenChange={open => { if (!open) setSplitKey(null); }}>
			<DialogContent className="sm:max-w-2xl" onCloseAutoFocus={event => {
				if (splitTrigger.current?.isConnected) {
					event.preventDefault();
					splitTrigger.current.focus();
				}
			}}>
				<DialogHeader>
					<DialogTitle>Account split: {splitHead?.Label ?? splitHead?.ExpShortCode}</DialogTitle>
					<DialogDescription>Split the full head amount across posting accounts, or remove every row to post one account.</DialogDescription>
				</DialogHeader>
				{splitHead && accounts && <>
					<div className="max-h-[45vh] overflow-auto rounded-md border">
						<table aria-label="Account split" className="w-full min-w-[30rem] text-sm">
							<thead className="sticky top-0 bg-slate-50 text-left"><tr>
								<th className="p-2">Account name</th><th className="w-36 p-2 text-right">Amount</th><th className="w-12 p-2"><span className="sr-only">Remove</span></th>
							</tr></thead>
							<tbody>{splitRows.map((split, position) => <tr key={position} className="border-t align-top">
								<td className="p-2"><ErpLookup id={`${id}-split-${splitHead.SNo}-${position}`} lookupId={accounts.lookupId}
									label={`Split ${position + 1} account`} value={split.accountCode} fallbackLabel={split.accountName ?? undefined}
									disabled={false} required={false}
									onChange={(code, name) => setSplitRows(current => current.map((item, index) => index === position
										? { ...item, accountCode: code, accountName: code ? name ?? null : null } : item))} /></td>
								<td className="p-2"><Input aria-label={`Split ${position + 1} amount`} inputMode="decimal" className="text-right tabular-nums"
									value={split.amount} onChange={event => setSplitRows(current => current.map((item, index) => index === position
										? { ...item, amount: event.target.value } : item))} /></td>
								<td className="p-2"><Button type="button" variant="ghost" size="icon" aria-label={`Remove split ${position + 1}`}
									onClick={() => setSplitRows(current => current.filter((_, index) => index !== position))}>
									<Trash2 className="size-4" /></Button></td>
							</tr>)}</tbody>
						</table>
					</div>
					<div className="flex flex-wrap items-center justify-between gap-3 rounded bg-slate-50 p-2 text-sm tabular-nums">
						<Button type="button" variant="outline" size="sm"
							onClick={() => setSplitRows(current => [...current, { accountCode: null, accountName: null, amount: '' }])}>
							<Plus className="size-4" />Add row</Button>
						<span>Split of: <strong>{expenseAmountTotal([{ Amount: splitHead.Amount }])}</strong></span>
						<span aria-live="polite">To split: <strong>{splitRemaining(splitHead.Amount, splitRows)}</strong></span>
					</div>
					{splitFailure && <p role="alert" className="text-sm text-destructive">{splitFailure}</p>}
				</>}
				<DialogFooter>
					<DialogClose asChild><Button type="button" variant="outline">Cancel</Button></DialogClose>
					<Button type="button" onClick={applySplit}>OK</Button>
				</DialogFooter>
			</DialogContent>
		</Dialog>
	</div>;
}
