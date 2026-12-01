'use client';

import { Plus } from 'lucide-react';
import dynamic from 'next/dynamic';
import { Button } from '@/components/ui/button';
import { lookupResolver, lookupResolveSchema, type LookupDefinition, type LookupOption } from '@/lib/erp-lookups';
import { api } from '@/lib/poc-api';

const ErpMasterDrawer = dynamic(() => import('@/components/erp-master-drawer').then(module => module.ErpMasterDrawer), { ssr: false });

export type LookupCreateBinding = NonNullable<LookupDefinition['create']>;

export function LookupCreateButton({ binding, onCreate }: {
	binding: LookupCreateBinding; onCreate: (binding: LookupCreateBinding) => void;
}) {
	return <Button type="button" variant="ghost" className="h-7 px-2 text-xs text-blue-700"
		aria-label={`Add new: ${binding.title}`} onClick={() => onCreate(binding)}>
		<Plus className="size-3" />Add new
	</Button>;
}

export function LookupCreateDrawer({ binding, lookupId, scope, contextVersion, onCreated, onClose, onCloseAutoFocus }: {
	binding: LookupCreateBinding; lookupId: string; scope: string; contextVersion: string;
	onCreated: (option: LookupOption) => void; onClose: () => void; onCloseAutoFocus: (event: Event) => void;
}) {
	return <ErpMasterDrawer masterId={binding.masterId} mode="new" fromLookup
		fromLookupId={binding.masterId === 'item-master' ? lookupId : undefined} fieldValueHelp={binding.fieldValueHelp ?? undefined}
		onSaved={async record => {
			lookupResolver.invalidate(scope, lookupId);
			const resolved = await api(`/value-help/${encodeURIComponent(lookupId)}/resolve`, lookupResolveSchema,
				{ method: 'POST', headers: { 'X-ERP-Context': contextVersion }, body: JSON.stringify({ keys: [record.id] }) });
			const option = resolved.options.find(option => option.key === record.id);
			if (!option) throw new Error('The saved master is not eligible for this lookup. Review its configuration before selecting it.');
			onCreated(option);
		}} onClose={onClose} onCloseAutoFocus={onCloseAutoFocus} />;
}
