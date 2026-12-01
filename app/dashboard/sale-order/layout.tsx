'use client';

import Link from 'next/link';
import { useNavigation } from '@/components/erp-navigation';
import { useSession } from '@/components/poc-session';

export default function SalesLayout({ children }: { children: React.ReactNode }) {
	const session = useSession();
	const { modules } = useNavigation();
	const administration = modules.flatMap(module => module.items).find(item => item.implemented &&
		item.href === '/dashboard/manage-users/permissions');
	if (!session.capabilities.view) return <p role="alert">Sales access is not permitted.</p>;
	return <>
		{administration && <div className="border-b px-4 py-1 text-right">
			<Link className="text-xs text-muted-foreground underline-offset-4 hover:underline" href={administration.href}
				onClick={event => {
					if (!window.dispatchEvent(new Event('poc:before-navigation', { cancelable: true }))) event.preventDefault();
				}}>
				Manage user permissions in Utility
			</Link>
		</div>}
		{children}
	</>;
}
