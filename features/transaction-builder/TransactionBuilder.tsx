'use client';

import { useEffect, useRef, useState, type FormEvent } from 'react';
import { Button } from '@/components/ui/button';
import { ApiError, api, errorMessage } from '@/lib/poc-api';
import { FieldCatalog } from './FieldCatalog';
import { RuleEditor, type RuleDraft } from './RuleEditor';
import {
	builderPath, configuredFields, fieldKey, isNumeric, maxFields, maxRules, publishDraft, snapshotSchema,
	type CatalogField, type FieldConfig, type Snapshot,
} from './transaction-builder-api';

export function TransactionBuilder() {
	const [snapshot, setSnapshot] = useState<Snapshot>();
	const [fields, setFields] = useState<FieldConfig[]>([]);
	const [rules, setRules] = useState<RuleDraft[]>([]);
	const [loading, setLoading] = useState(true);
	const [publishing, setPublishing] = useState(false);
	const [reloadRequired, setReloadRequired] = useState(false);
	const [attempt, setAttempt] = useState(0);
	const [error, setError] = useState('');
	const [notice, setNotice] = useState('');
	const nextRuleId = useRef(0);
	const busy = useRef(false);
	const draftRules = rules.map(item => item.rule);
	const dirty = !!snapshot && (
		JSON.stringify(fields) !== JSON.stringify(configuredFields(snapshot.fields)) ||
		JSON.stringify(draftRules) !== JSON.stringify(snapshot.rules)
	);
	const canPublish = !!snapshot && (snapshot.revision === 0 || dirty) && !loading && !publishing && !reloadRequired;

	useEffect(() => {
		const controller = new AbortController();
		api(builderPath, snapshotSchema, { signal: controller.signal }).then(result => {
			if (controller.signal.aborted) return;
			setSnapshot(result);
			setFields(configuredFields(result.fields));
			setRules(result.rules.map(rule => ({ id: nextRuleId.current++, rule })));
			setReloadRequired(false);
		}).catch((failure: unknown) => {
			if (!controller.signal.aborted) setError(`Could not load the definition. ${errorMessage(failure)}`);
		}).finally(() => {
			if (!controller.signal.aborted) setLoading(false);
		});
		return () => controller.abort();
	}, [attempt]);

	useEffect(() => {
		function guard(event: Event) {
			if (busy.current || (dirty && !window.confirm('Discard unpublished Transaction Builder changes?'))) {
				event.preventDefault();
			}
		}
		function beforeUnload(event: BeforeUnloadEvent) {
			if (dirty || busy.current) event.preventDefault();
		}
		window.addEventListener('poc:before-navigation', guard);
		window.addEventListener('beforeunload', beforeUnload);
		return () => {
			window.removeEventListener('poc:before-navigation', guard);
			window.removeEventListener('beforeunload', beforeUnload);
		};
	}, [dirty]);

	function reload() {
		if (loading || busy.current || (dirty && !window.confirm('Discard your changes and reload the published definition?'))) return;
		setError('');
		setNotice('');
		setLoading(true);
		setAttempt(value => value + 1);
	}

	async function publish(event: FormEvent<HTMLFormElement>) {
		event.preventDefault();
		if (!snapshot || !canPublish || busy.current) return;
		setError('');
		setNotice('');
		let payload;
		try {
			payload = publishDraft(snapshot.revision, fields, draftRules, snapshot.fields);
		} catch (failure) {
			setError(errorMessage(failure));
			return;
		}

		busy.current = true;
		setPublishing(true);
		try {
			const result = await api(builderPath, snapshotSchema, { method: 'PUT', body: JSON.stringify(payload) });
			setSnapshot(result);
			setFields(configuredFields(result.fields));
			setRules(result.rules.map(rule => ({ id: nextRuleId.current++, rule })));
			setNotice(`Sales Order definition published as revision ${result.revision}.`);
		} catch (failure) {
			if (!(failure instanceof ApiError) || failure.status >= 500) {
				setReloadRequired(true);
				setError(`Publish could not be confirmed. Reload to check the published revision before trying again. ${errorMessage(failure)}`);
			} else {
				setError(`Publish failed. ${errorMessage(failure)}`);
			}
		} finally {
			busy.current = false;
			setPublishing(false);
		}
	}

	function updateField(field: CatalogField, config?: FieldConfig) {
		const key = fieldKey(field.section, field.name);
		setNotice('');
		setFields(current => {
			const index = current.findIndex(item => fieldKey(item.section, item.column) === key);
			if (!config) return current.filter((_, position) => position !== index);
			if (index === -1) return [...current, config];
			return current.map((item, position) => position === index ? config : item);
		});
	}

	const eligible = new Set(snapshot?.fields.filter(field => field.eligible && !field.protected && !field.core)
		.map(field => fieldKey(field.section, field.name)));
	const numericFields = new Set(snapshot?.fields.filter(isNumeric).map(field => fieldKey(field.section, field.name)));
	const targets = fields.filter(field => field.permission === 'A' && eligible.has(fieldKey(field.section, field.column)));
	return <section className="erp-listing min-w-0 overflow-hidden rounded-md border border-slate-200 bg-white">
		<form noValidate onSubmit={publish}>
			<header className="flex flex-wrap items-center justify-between gap-3 border-b border-slate-200 px-4 py-3 md:px-5">
				<div>
					<p className="text-xs text-slate-500">Utility / Sales Order</p>
					<h1 className="text-lg font-semibold">Transaction Builder</h1>
					<p className="text-sm text-slate-600">Configure existing columns and rules for Sales Order. This tool cannot change the database schema.</p>
				</div>
				<div className="flex flex-wrap items-center gap-2">
					<Button type="button" variant="outline" disabled={loading || publishing} onClick={reload}>
						{snapshot ? 'Reload published' : 'Retry load'}
					</Button>
					<Button type="submit" disabled={!canPublish}>
						{publishing ? 'Publishing…' : 'Publish definition'}
					</Button>
				</div>
			</header>
			{snapshot && <p className="border-b border-slate-200 px-4 py-2 text-sm text-slate-600">
				Published revision {snapshot.revision}{dirty ? ' · Unpublished changes' : ''}
			</p>}
			{error && <p role="alert" className="border-b border-red-100 bg-red-50 px-4 py-2 text-sm text-red-800">{error}</p>}
			{notice && <p role="status" className="border-b border-emerald-100 bg-emerald-50 px-4 py-2 text-sm text-emerald-800">{notice}</p>}
			{loading && <p role="status" className="px-4 py-2 text-sm text-slate-600">Loading Sales Order definition…</p>}
			{snapshot && <fieldset disabled={loading || publishing} className="min-w-0 space-y-5 px-4 py-4 md:px-5">
				<section className="space-y-3">
					<div>
						<h2 className="font-semibold">Field catalog <span className="text-sm font-normal text-slate-500">({fields.length}/{maxFields} configured)</span></h2>
						<p className="text-sm text-slate-600">Core fields are informational. Removing an extension from the definition does not delete its stored values.</p>
					</div>
					<FieldCatalog catalog={snapshot.fields} fields={fields} rules={draftRules} update={updateField} />
				</section>
				<RuleEditor rules={rules} targets={targets} numericFields={numericFields} add={target => {
					if (rules.length >= maxRules) return;
					setNotice('');
					const id = nextRuleId.current++;
					setRules(current => [...current, {
						id, rule: { event: 'LoadDefaults', section: target.section, field: target.column, operator: 'empty', value: null, message: null },
					}]);
				}} update={(id, rule) => {
					setNotice('');
					setRules(current => current.map(item => item.id === id ? { id, rule } : item));
				}} remove={id => {
					setNotice('');
					setRules(current => current.filter(item => item.id !== id));
				}} />
			</fieldset>}
		</form>
	</section>;
}
