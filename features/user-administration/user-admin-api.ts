import { z } from 'zod';

export const base = '/user-administration/users';
export const userSchema = z.object({
	username: z.string(), code: z.string().nullable(), description: z.string().nullable(), administrator: z.boolean(),
	protected: z.boolean(), sites: z.array(z.string()), version: z.string(),
	archived: z.boolean(), linkedUsers: z.array(z.string()),
});
export const listingSchema = z.object({
	users: z.array(userSchema), sites: z.array(z.object({ code: z.string(), name: z.string() })),
	canEdit: z.boolean(), canCreate: z.boolean(), canReset: z.boolean(),
	canDelete: z.boolean(), hasMore: z.boolean(), canEditPermissions: z.boolean(),
});
export const grantSchema = z.object({
	module: z.string(), name: z.string(), label: z.string(), parent: z.string(), placement: z.string(),
	active: z.boolean().nullable(), rights: z.string().nullable(), locked: z.boolean(), version: z.string(),
});
export type User = z.infer<typeof userSchema>;
export type Listing = z.infer<typeof listingSchema>;
export type Grant = z.infer<typeof grantSchema>;
export const userPath = (name: string) => `${base}/${encodeURIComponent(name)}`;
export const json = (method: string, value: unknown) => ({ method, body: JSON.stringify(value) });
