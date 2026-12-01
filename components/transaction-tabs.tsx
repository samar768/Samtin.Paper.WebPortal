'use client';

import { useId, useState, type KeyboardEvent, type ReactNode } from 'react';

export type TransactionTab = { label: string; content: ReactNode };

/** Windows-style section tabs of a transaction form (General, Terms and Conditions, ...) with keyboard navigation. */
export function TransactionTabs({ label, tabs }: { label: string; tabs: TransactionTab[] }) {
	const id = useId();
	const [active, setActive] = useState(0);

	function navigate(event: KeyboardEvent<HTMLButtonElement>, index: number) {
		const delta = event.key === 'ArrowRight' ? 1 : event.key === 'ArrowLeft' ? -1 : 0;
		const next = delta ? (index + delta + tabs.length) % tabs.length
			: event.key === 'Home' ? 0 : event.key === 'End' ? tabs.length - 1 : undefined;
		if (next === undefined) return;
		event.preventDefault();
		setActive(next);
		event.currentTarget.parentElement?.querySelectorAll<HTMLButtonElement>('[role="tab"]')[next]?.focus();
	}

	return <div className="space-y-3">
		<div role="tablist" aria-label={label} className="flex flex-wrap gap-1 rounded-lg border bg-slate-50 p-1">
			{tabs.map((tab, index) => <button key={tab.label} type="button" role="tab" id={`${id}-tab-${index}`}
				aria-controls={`${id}-panel-${index}`} aria-selected={active === index} tabIndex={active === index ? 0 : -1}
				className={`rounded-md border px-3 py-1.5 text-xs font-medium focus-visible:outline-2 focus-visible:outline-blue-500 ${active === index
					? 'border-blue-200 bg-blue-50 text-blue-700' : 'border-transparent text-slate-600 hover:bg-white'}`}
				onClick={() => setActive(index)} onKeyDown={event => navigate(event, index)}>{tab.label}</button>)}
		</div>
		{tabs.map((tab, index) => <section key={tab.label} role="tabpanel"
			id={`${id}-panel-${index}`} aria-labelledby={`${id}-tab-${index}`} hidden={active !== index} tabIndex={0} className="space-y-3">
			{tab.content}
		</section>)}
	</div>;
}
