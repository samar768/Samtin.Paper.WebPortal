'use client';

import { Button } from '@/components/ui/button';
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog';

export type SaveConfirmation = { code: string; message: string };

/** Windows Yes/No prompts returned by the server as 409 confirmation_required; Yes resubmits with their codes. */
export function SaveConfirmationDialog({ open, items, busy, onCancel, onConfirm, description = 'The Windows ERP asks the following before saving.' }: {
	open: boolean; items: SaveConfirmation[] | null; busy: boolean; onCancel: () => void; onConfirm: (codes: string[]) => void;
	description?: string;
}) {
	return <Dialog open={open} onOpenChange={value => { if (!value && !busy) onCancel(); }}>
		<DialogContent className="max-w-lg">
			<DialogHeader><DialogTitle>Confirm before saving</DialogTitle>
				<DialogDescription>{description}</DialogDescription></DialogHeader>
			<ul className="list-disc space-y-1 pl-5 text-xs text-slate-700">{items?.map(item => <li key={item.code}>{item.message}</li>)}</ul>
			<DialogFooter>
				<Button variant="outline" disabled={busy} onClick={onCancel}>No</Button>
				<Button disabled={busy} onClick={() => onConfirm(items?.map(item => item.code) ?? [])}>Yes, save</Button>
			</DialogFooter>
		</DialogContent>
	</Dialog>;
}
