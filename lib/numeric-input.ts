export type NumericInputFormat = {
	decimal?: boolean;
	signed?: boolean;
	maxLength?: number;
};

export function acceptsNumericDraft(value: string, { decimal = false, signed = true, maxLength }: NumericInputFormat = {}) {
	if (maxLength !== undefined && value.length > maxLength) return false;
	const digits = signed && /^[+-]/.test(value) ? value.slice(1) : value;
	return decimal ? !/[^0-9.]/.test(digits) && digits.indexOf('.') === digits.lastIndexOf('.') : !/[^0-9]/.test(digits);
}
