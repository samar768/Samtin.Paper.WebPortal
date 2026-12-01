import Link from 'next/link';
import type { ReactNode } from 'react';

export function TransactionHeading({ href, backLabel, title, children }: {
	href: string; backLabel: string; title: string; children: ReactNode;
}) {
	return <div className="flex flex-wrap justify-between gap-3 items-center">
		<div><Link className="text-xs text-blue-600" href={href}>← {backLabel}</Link>
			<h1 className="text-xl text-slate-900 font-semibold mt-1">{title}</h1>
			<p className="text-[11px] text-slate-400">{children}</p></div>
	</div>;
}

export function TransactionFields({ title, children, compact = false }: { title: string; children: ReactNode; compact?: boolean }) {
	return <section className="rounded-lg border border-slate-200 bg-white p-3 space-y-2">
		<h2 className="font-semibold text-xs text-slate-900">{title}</h2>
		<div className={`grid grid-cols-2 gap-x-3 gap-y-2 sm:grid-cols-3${compact ? '' : ' lg:grid-cols-4 xl:grid-cols-6'}`}>{children}</div>
	</section>;
}
