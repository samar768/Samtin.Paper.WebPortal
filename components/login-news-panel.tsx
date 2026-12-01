import { CalendarDays, Megaphone } from 'lucide-react';

export type NewsItem = {
	id: string;
	category: string;
	date: string;
	title: string;
	summary: string;
};

// Static for now; replace with a database-driven feed later.
export const LOGIN_NEWS: NewsItem[] = [
	{
		id: 'month-end-closing',
		category: 'Announcement',
		date: '20 Nov 2026',
		title: 'Month-end closing schedule',
		summary: 'Accounts close on the last working day. Submit pending vouchers and bills before the cut-off.',
	},
	{
		id: 'sales-order-workspace',
		category: 'Release',
		date: '14 Nov 2026',
		title: 'New sales order workspace',
		summary: 'Create and review sales orders in tabbed workspaces, with faster lookups and inline approvals.',
	},
	{
		id: 'account-security',
		category: 'Reminder',
		date: '08 Nov 2026',
		title: 'Keep your account secure',
		summary: 'Do not share your login. Contact your ERP administrator if you need access or a password reset.',
	},
];

export function LoginNewsPanel() {
	return (
		<aside className="relative flex flex-col justify-center overflow-hidden bg-gradient-to-br from-slate-900 via-blue-950 to-blue-700 px-6 py-12 text-white sm:px-12">
			<div className="pointer-events-none absolute -right-24 -top-24 size-80 rounded-full bg-white/5" />
			<div className="pointer-events-none absolute -bottom-32 -left-16 size-96 rounded-full bg-blue-400/10" />
			<div className="relative mx-auto w-full max-w-lg">
				<div className="inline-flex items-center gap-2 rounded-full bg-white/10 px-3 py-1 text-xs font-medium text-blue-100 ring-1 ring-white/15">
					<Megaphone className="size-3.5" />
					Latest from PaperSoft
				</div>
				<h2 className="mt-5 text-3xl font-semibold tracking-tight">News &amp; announcements</h2>
				<p className="mt-2 text-sm text-blue-100/80">Updates from your ERP team, shared as they happen.</p>
				<ul className="mt-8 space-y-4">
					{LOGIN_NEWS.map((item) => (
						<li key={item.id} className="rounded-xl border border-white/10 bg-white/5 p-5 backdrop-blur-sm">
							<div className="flex items-center justify-between gap-3 text-xs">
								<span className="font-medium uppercase tracking-wider text-blue-200">{item.category}</span>
								<span className="inline-flex items-center gap-1 text-blue-100/70">
									<CalendarDays className="size-3.5" />
									{item.date}
								</span>
							</div>
							<h3 className="mt-2 text-base font-medium">{item.title}</h3>
							<p className="mt-1.5 text-sm leading-relaxed text-blue-100/80">{item.summary}</p>
						</li>
					))}
				</ul>
			</div>
		</aside>
	);
}
