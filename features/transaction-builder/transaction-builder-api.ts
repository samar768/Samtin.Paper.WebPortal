import { z } from 'zod';

export const builderPath = '/transaction-builder/sales-order';
export const maxRules = 32;
export const maxFields = 128;
export const maxLabelLength = 100;
export const maxMessageLength = 200;

const permissionSchema = z.enum(['A', 'M']);
const catalogFieldSchema = z.object({
	section: z.string(), name: z.string(), sqlType: z.string(), length: z.number(), precision: z.number(),
	scale: z.number(), nullable: z.boolean(), protected: z.boolean(), defaultDefinition: z.string().nullable(),
	eligible: z.boolean(), core: z.boolean(), label: z.string().nullable(), permission: permissionSchema.nullable(),
	description: z.string().nullable().optional(),
});
const ruleSchema = z.object({
	event: z.enum(['LoadDefaults', 'BeforeSave']), section: z.string(), field: z.string(),
	operator: z.enum(['empty', 'lessThanOrEqual']), value: z.string().nullable(), message: z.string().nullable(),
});
export const snapshotSchema = z.object({
	revision: z.number(), fields: z.array(catalogFieldSchema), rules: z.array(ruleSchema),
});

export type CatalogField = z.infer<typeof catalogFieldSchema>;
export type Rule = z.infer<typeof ruleSchema>;
export type Snapshot = z.infer<typeof snapshotSchema>;
export type Permission = z.infer<typeof permissionSchema>;
export type FieldConfig = { section: string; column: string; label: string; permission: Permission };

export const fieldKey = (section: string, name: string) => JSON.stringify([section, name]);
export const isNumeric = (field: CatalogField) => ['decimal', 'numeric', 'int', 'smallint', 'bigint', 'tinyint'].includes(field.sqlType);
export const sectionLabel = (section: string) => {
	switch (section.toLowerCase()) {
		case 'header': return 'Header';
		case 'line':
		case 'lines': return 'Lines';
		default: return section;
	}
};

export function configuredFields(fields: CatalogField[]): FieldConfig[] {
	return fields.flatMap(({ core, section, name, label, permission }) =>
		!core && label !== null && permission !== null ? [{ section, column: name, label, permission }] : []);
}

export function publishDraft(revision: number, fields: FieldConfig[], rules: Rule[], catalog: CatalogField[]) {
	const catalogByKey = new Map(catalog.map(field => [fieldKey(field.section, field.name), field]));
	const targets = new Set<string>();
	if (fields.length > maxFields) throw new Error(`Publish at most ${maxFields} configured fields.`);
	const normalizedFields = fields.map(field => {
		const key = fieldKey(field.section, field.column);
		const source = catalogByKey.get(key);
		const label = field.label.trim();
		if (!source?.eligible || source.core || source.protected) throw new Error(`${field.column} is no longer eligible. Remove its configuration before publishing.`);
		if (!label || label.length > maxLabelLength) throw new Error(`Enter a display label of up to ${maxLabelLength} characters for ${field.column}.`);
		if (field.permission === 'A') targets.add(key);
		return { ...field, label };
	});

	if (rules.length > maxRules) throw new Error(`Publish at most ${maxRules} rules.`);
	const used = new Set<string>();
	const normalizedRules = rules.map((rule, index): Rule => {
		const { event, section, field, operator, value, message } = rule;
		const title = `Rule ${index + 1}`;
		const key = fieldKey(section, field);
		if (!targets.has(key)) throw new Error(`${title} must target a configured A field.`);
		const identity = JSON.stringify([event, section, field, event === 'LoadDefaults' ? 'empty' : operator]);
		if (used.has(identity)) throw new Error(`${title} duplicates an event and condition already set for ${field}.`);
		used.add(identity);
		if (event === 'LoadDefaults') {
			if (!value?.trim()) throw new Error(`${title} requires a default value.`);
			return { event, section, field, operator: 'empty', value, message: null };
		}
		const numericValue = value?.trim() ?? '';
		if (operator === 'lessThanOrEqual') {
			const source = catalogByKey.get(key);
			if (!source || !isNumeric(source)) throw new Error(`${title} requires a numeric field for comparison.`);
			if (!/^[+-]?(?:\d+(?:\.\d*)?|\.\d+)$/.test(numericValue) || !Number.isFinite(Number(numericValue))) {
				throw new Error(`${title} requires a numeric comparison value.`);
			}
		}
		const text = message?.trim();
		if (!text || text.length > maxMessageLength) throw new Error(`${title} requires a rejection message of up to ${maxMessageLength} characters.`);
		return { event, section, field, operator, value: operator === 'empty' ? null : numericValue, message: text };
	});
	return { revision, fields: normalizedFields, rules: normalizedRules };
}
