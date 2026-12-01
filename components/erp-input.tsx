'use client';

import type { ComponentProps } from 'react';
import { Input } from '@/components/ui/input';
import { acceptsNumericDraft, type NumericInputFormat } from '@/lib/numeric-input';
import { cn } from '@/lib/utils';

type ValueInputProps = Omit<ComponentProps<typeof Input>, 'type' | 'inputMode' | 'onChange' | 'defaultValue' | 'value'> & {
	value: string;
	onValueChange: (value: string) => void;
};

export function ErpTextInput({ onValueChange, ...props }: ValueInputProps) {
	return <Input {...props} type="text" onChange={event => onValueChange(event.currentTarget.value)} />;
}

export function ErpNumericInput({ decimal, signed, maxLength, className, onValueChange, ...props }: ValueInputProps & NumericInputFormat) {
	return <Input {...props} type="text" inputMode={decimal ? 'decimal' : 'numeric'}
		className={cn('text-right tabular-nums', className)}
		onChange={event => {
			const next = event.currentTarget.value;
			if (acceptsNumericDraft(next, { decimal, signed, maxLength })) onValueChange(next);
		}} />;
}
