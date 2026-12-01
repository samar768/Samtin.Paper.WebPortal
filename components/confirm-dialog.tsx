'use client';

import { useCallback, useRef, useState } from 'react';
import { CircleHelp, TriangleAlert } from 'lucide-react';
import { Button } from '@/components/ui/button';
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { cn } from '@/lib/utils';

export type ConfirmOptions = {
	title?: string;
	message: string;
	confirmLabel?: string;
	cancelLabel?: string;
	tone?: 'default' | 'danger';
};

export function useConfirmDialog() {
	const [state, setState] = useState<{ options: ConfirmOptions; open: boolean } | null>(null);
	const resolver = useRef<((confirmed: boolean) => void) | null>(null);

	const settle = useCallback((confirmed: boolean) => {
		resolver.current?.(confirmed);
		resolver.current = null;
		setState(previous => previous && { ...previous, open: false });
	}, []);

	const confirm = useCallback((options: ConfirmOptions) => new Promise<boolean>(resolve => {
		resolver.current?.(false);
		resolver.current = resolve;
		setState({ options, open: true });
	}), []);

	const options = state?.options;
	const danger = options?.tone === 'danger';
	const Icon = danger ? TriangleAlert : CircleHelp;
	const dialog = <Dialog open={state?.open ?? false} onOpenChange={open => { if (!open) settle(false); }}>
		<DialogContent className="sm:max-w-md" showCloseButton={false}>
			<DialogHeader>
				<div className="flex items-start gap-4">
					<span className={cn('flex size-10 shrink-0 items-center justify-center rounded-full',
						danger ? 'bg-red-50 text-red-600' : 'bg-blue-50 text-blue-600')}>
						<Icon className="size-5" />
					</span>
					<div className="min-w-0 space-y-1.5 text-left">
						<DialogTitle>{options?.title ?? (danger ? 'Confirm deletion' : 'Please confirm')}</DialogTitle>
						<DialogDescription className="text-slate-600">{options?.message}</DialogDescription>
					</div>
				</div>
			</DialogHeader>
			<DialogFooter className="mt-2">
				<Button variant="outline" onClick={() => settle(false)}>{options?.cancelLabel ?? 'Cancel'}</Button>
				<Button variant={danger ? 'destructive' : 'default'}
					onClick={() => settle(true)}>
					{options?.confirmLabel ?? (danger ? 'Delete' : 'Confirm')}
				</Button>
			</DialogFooter>
		</DialogContent>
	</Dialog>;

	return { confirm, dialog };
}
