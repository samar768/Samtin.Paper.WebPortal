import { GridScrollViewport } from '@/components/grid-scroll-viewport';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { fieldKey, maxFields, maxLabelLength, sectionLabel, type CatalogField, type FieldConfig, type Permission, type Rule } from './transaction-builder-api';

export const builderSelect = 'h-8 w-full rounded-md border border-input bg-background px-2 text-sm focus-visible:outline-2 focus-visible:outline-ring disabled:opacity-50';
const headings = ['Column', 'SQL type', 'Length', 'Precision', 'Scale', 'Nullable', 'SQL default', 'Status', 'Display label', 'Permission', 'Action'];

export function FieldCatalog({ catalog, fields, rules, update }: {
	catalog: CatalogField[];
	fields: FieldConfig[];
	rules: Rule[];
	update: (field: CatalogField, config?: FieldConfig) => void;
}) {
	const byKey = new Map(fields.map(field => [fieldKey(field.section, field.column), field]));
	const ruleTargets = new Set(rules.map(rule => fieldKey(rule.section, rule.field)));
	const groups = new Map<string, CatalogField[]>();
	for (const field of catalog) {
		const group = groups.get(field.section);
		if (group) group.push(field);
		else groups.set(field.section, [field]);
	}
	const sections = [...groups.keys()].sort((a, b) => Number(b.toLowerCase() === 'header') - Number(a.toLowerCase() === 'header'));

	if (!sections.length) return <p className="text-sm text-slate-600">No columns were returned.</p>;
	return sections.map(section => <section key={section} className="min-w-0 space-y-2">
		<h3 className="text-sm font-semibold">{sectionLabel(section)} columns</h3>
		<div className="overflow-hidden rounded-md border border-slate-200">
			<GridScrollViewport className="max-h-72" label={`${sectionLabel(section)} column catalog`}>
				<table aria-label={`${sectionLabel(section)} columns`} className="w-full min-w-[61rem] text-left text-xs">
					<thead className="erp-listing-head sticky top-0 z-10">
						<tr>{headings.map(label => <th key={label} scope="col" className="whitespace-nowrap px-2 py-2">{label}</th>)}</tr>
					</thead>
					<tbody>{groups.get(section)?.map(field => {
						const key = fieldKey(section, field.name);
						const config = byKey.get(key);
						const usedByRules = ruleTargets.has(key);
						const editable = field.eligible && !field.core && !field.protected;
						const accessibleName = `${sectionLabel(section)} ${field.name}`;
						const statuses = [
							field.core && 'Core', field.protected && 'Protected', config && 'Configured',
							editable && !config && 'Eligible', !editable && !field.core && !field.protected && 'Not eligible',
						].filter(Boolean).join(' · ');
						return <tr key={key} className="erp-listing-row border-t border-slate-100">
							<th scope="row" className="px-2 py-1.5 font-medium">
								<span className="whitespace-nowrap">{field.name}</span>
								{field.description && <span className="block font-normal text-slate-500">{field.description}</span>}
							</th>
							<td className="px-2 py-1.5">{field.sqlType}</td>
							<td className="px-2 py-1.5">{field.length}</td>
							<td className="px-2 py-1.5">{field.precision}</td>
							<td className="px-2 py-1.5">{field.scale}</td>
							<td className="px-2 py-1.5">{field.nullable ? 'Yes' : 'No'}</td>
							<td className="min-w-20 max-w-36 break-words px-2 py-1.5">{field.defaultDefinition ?? '—'}</td>
							<td className="min-w-20 px-2 py-1.5">{statuses}</td>
							<td className="min-w-36 px-2 py-1.5">{config && editable ?
								<Input aria-label={`Display label for ${accessibleName}`} className="h-8" maxLength={maxLabelLength} value={config.label}
									onChange={event => update(field, { ...config, label: event.target.value })} /> : config?.label ?? '—'}</td>
							<td className="min-w-32 px-2 py-1.5">{config && editable ?
								<select aria-label={`Permission for ${accessibleName}`} className={builderSelect} value={config.permission}
									onChange={event => update(field, { ...config, permission: event.target.value as Permission })}>
									<option value="A">A — Authorized Sales users</option>
									<option value="M" disabled={usedByRules}>M — Metadata administrator</option>
								</select> : config?.permission ?? '—'}</td>
							<td className="whitespace-nowrap px-2 py-1.5">{config ? (usedByRules ?
								<span className="text-slate-600">Used by rules</span> :
								<Button type="button" size="sm" variant="outline" aria-label={`Remove configuration for ${accessibleName}`}
									onClick={() => update(field)}>Remove</Button>) : editable &&
									<Button type="button" size="sm" variant="outline" aria-label={`Configure ${accessibleName}`} disabled={fields.length >= maxFields}
										onClick={() => update(field, { section, column: field.name, label: field.name, permission: 'A' })}>Configure</Button>}</td>
						</tr>;
					})}</tbody>
				</table>
			</GridScrollViewport>
		</div>
	</section>);
}
