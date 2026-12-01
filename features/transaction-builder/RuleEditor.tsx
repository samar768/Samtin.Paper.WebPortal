import { useState } from 'react';
import { z } from 'zod';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { api, errorMessage } from '@/lib/poc-api';
import { builderSelect } from './FieldCatalog';
import { builderPath, fieldKey, maxMessageLength, maxRules, sectionLabel, type FieldConfig, type Rule } from './transaction-builder-api';

export type RuleDraft = { id: number; rule: Rule };

const previewSchema = z.object({ value: z.string().nullable(), rejection: z.string().nullable() });

function RulePreview({ field, rule }: { field: FieldConfig; rule: Rule }) {
	const [sample, setSample] = useState('');
	const [result, setResult] = useState<z.infer<typeof previewSchema>>();
	const [error, setError] = useState('');
	const [busy, setBusy] = useState(false);

	async function preview() {
		setBusy(true);
		setResult(undefined);
		setError('');
		try {
			setResult(await api(`${builderPath}/preview`, previewSchema, {
				method: 'POST', body: JSON.stringify({ field, rule, sample: sample || null }),
			}));
		} catch (failure) {
			setError(errorMessage(failure));
		} finally {
			setBusy(false);
		}
	}

	return <div className="flex flex-wrap items-end gap-2">
		<label className="space-y-1 text-sm">Sample value (optional)
			<Input className="h-8" disabled={busy} value={sample} onChange={event => {
				setSample(event.target.value); setResult(undefined); setError('');
			}} />
		</label>
		<Button type="button" size="sm" variant="outline" disabled={busy} onClick={() => void preview()}>
			{busy ? 'Evaluating…' : 'Preview rule'}
		</Button>
		{error && <p role="alert" className="basis-full text-sm text-red-700">{error}</p>}
		{result && <p role="status" className="basis-full text-sm">
			{result.rejection ? `Rejected: ${result.rejection}` :
				rule.event === 'LoadDefaults' ? `Result: ${result.value ?? '(empty)'}` : 'Accepted.'}
		</p>}
	</div>;
}

export function RuleEditor({ rules, targets, numericFields, add, update, remove }: {
	rules: RuleDraft[];
	targets: FieldConfig[];
	numericFields: Set<string>;
	add: (target: FieldConfig) => void;
	update: (id: number, rule: Rule) => void;
	remove: (id: number) => void;
}) {
	return <section className="space-y-3">
		<div className="flex flex-wrap items-start justify-between gap-2">
			<div>
				<h2 className="font-semibold">Rules <span className="text-sm font-normal text-slate-500">({rules.length}/{maxRules})</span></h2>
				<p className="text-sm text-slate-600">Rules can only target configured A fields. Place a field in the Sales Order UI before publishing a rule that requires user input.</p>
			</div>
			<Button type="button" variant="outline" size="sm" disabled={!targets.length || rules.length >= maxRules}
				onClick={() => add(targets[0])}>Add rule</Button>
		</div>
		{!rules.length && <p className="text-sm text-slate-600">{targets.length ? 'No rules configured.' : 'Configure an A field to add a rule.'}</p>}
		{rules.map(({ id, rule }, index) => {
			const defaults = rule.event === 'LoadDefaults';
			const key = fieldKey(rule.section, rule.field);
			const target = targets.find(field => fieldKey(field.section, field.column) === key);
			const change = (patch: Partial<Rule>) => update(id, { ...rule, ...patch });
			return <fieldset key={id} className="space-y-2 rounded-md border border-slate-200 px-3 pb-3">
				<legend className="px-1 text-sm font-medium">Rule {index + 1}</legend>
				<div className="grid gap-2 sm:grid-cols-2 xl:grid-cols-3">
					<label className="space-y-1 text-sm">Event
						<select className={builderSelect} value={rule.event} onChange={event => change({
							event: event.target.value as Rule['event'], operator: 'empty', value: null, message: null,
						})}>
							<option value="LoadDefaults">Load defaults</option>
							<option value="BeforeSave">Before save</option>
						</select>
					</label>
					<label className="space-y-1 text-sm">Field
						<select className={builderSelect} value={key} onChange={event => {
							const target = targets.find(field => fieldKey(field.section, field.column) === event.target.value);
							if (target) change({ section: target.section, field: target.column });
						}}>
							{!targets.some(field => fieldKey(field.section, field.column) === key) &&
								<option value={key} disabled>{sectionLabel(rule.section)} / {rule.field} (unavailable)</option>}
							{targets.map(field => {
								const optionKey = fieldKey(field.section, field.column);
								return <option key={optionKey} value={optionKey}>
									{sectionLabel(field.section)} / {field.label.trim() || field.column} ({field.column})
								</option>;
							})}
						</select>
					</label>
					{defaults ? <div className="self-end pb-1 text-sm text-slate-700">Set value when the field is empty.</div> :
						<label className="space-y-1 text-sm">Reject when
							<select className={builderSelect} value={rule.operator} onChange={event => change({
								operator: event.target.value as Rule['operator'], value: null,
							})}>
								<option value="empty">Empty</option>
								<option value="lessThanOrEqual" disabled={!numericFields.has(key)}>Less than or equal to (numeric fields)</option>
							</select>
						</label>}
					{(defaults || rule.operator === 'lessThanOrEqual') &&
						<label className="space-y-1 text-sm">{defaults ? 'Default value' : 'Comparison value'}
							<Input className="h-8" inputMode={defaults ? undefined : 'decimal'} required value={rule.value ?? ''}
								onChange={event => change({ value: event.target.value })} />
						</label>}
					{!defaults && <label className="space-y-1 text-sm">Rejection message
						<Input className="h-8" required maxLength={maxMessageLength} value={rule.message ?? ''} onChange={event => change({ message: event.target.value })} />
					</label>}
				</div>
				{target && <RulePreview key={JSON.stringify([target, rule])} field={target} rule={rule} />}
				<Button type="button" variant="ghost" size="sm" aria-label={`Remove rule ${index + 1}`} onClick={() => remove(id)}>Remove rule</Button>
			</fieldset>;
		})}
	</section>;
}
