// "Draft from schema" for the test-values body editor (PROJECT.md 26): a value that follows a JSON schema, for the
// user to review and save. Never sent until saved. Fills required properties only; each value is the schema's
// const, then its example, then examples[0] (OpenAPI 3.1), then enum[0], then default, then a placeholder for its format,
// then one for its type.
type Schema = {
	$ref?: string;
	type?: string | string[];
	format?: string;
	const?: string | null;
	example?: unknown;
	examples?: unknown[];
	enum?: unknown[];
	default?: unknown;
	properties?: Record<string, Schema>;
	required?: string[];
	items?: Schema;
	minItems?: number;
	allOf?: Schema[];
	oneOf?: Schema[];
	anyOf?: Schema[];
	nullable?: boolean;
};

const FORMATS: Record<string, unknown> = {
	uuid: '00000000-0000-4000-8000-000000000000',
	'date-time': '2026-01-01T00:00:00Z',
	date: '2026-01-01',
	time: '00:00:00',
	email: 'user@example.com',
	uri: 'https://example.com',
	url: 'https://example.com',
	hostname: 'example.com',
	ipv4: '192.0.2.1',
	ipv6: '2001:db8::1'
};

// schemas: components.schemas, which "#/components/schemas/Name" refers to.
export function draftFromSchema(schema: unknown, schemas: Record<string, unknown> | null = null): unknown {
	return fit([schema as Schema], draft(schema as Schema, schemas ?? {}, []), schemas ?? {});
}

const types = (schema: Schema) => [schema.type ?? []].flat().filter((type) => type !== 'null');
const isText = (schema: Schema) => types(schema).join() === 'string';

// The schemas and what they are built on, as SchemaExample.Parts on the backend reads them: a $ref's target, the parts of an
// allOf, and a single option beside null.
function parts(sources: (Schema | undefined)[], schemas: Record<string, unknown>): Schema[] {
	const found = new Set<Schema>();
	const add = (schema: Schema | undefined) => {
		if (!schema || typeof schema !== 'object' || found.has(schema)) return;
		found.add(schema);
		const name = schema.$ref?.startsWith('#/components/schemas/') ? schema.$ref.split('/').pop()! : null;
		if (name && Object.hasOwn(schemas, name)) add(schemas[name] as Schema);
		schema.allOf?.forEach(add);
		for (const choice of [schema.anyOf, schema.oneOf]) {
			const options = choice?.filter((option) => option.type !== 'null') ?? [];
			if (options.length === 1) add(options[0]);
		}
	};
	sources.forEach(add);
	return [...found];
}

// YAML reads an unquoted 6004 as a number, also where the field only takes text. A saved body is sent as it is, so the draft
// writes it as text, as SchemaExample.Fit does for the values that come straight from the spec.
function fit(sources: (Schema | undefined)[], value: unknown, schemas: Record<string, unknown>): unknown {
	if (value === null || typeof value === 'string') return value;
	const all = parts(sources, schemas);
	if (typeof value !== 'object') return all.some(isText) ? String(value) : value;
	if (Array.isArray(value)) {
		const items = all.map((schema) => schema.items);
		return value.map((item) => fit(items, item, schemas));
	}
	return Object.fromEntries(
		Object.entries(value).map(([name, field]) => {
			const declared = all.map((schema) =>
				schema.properties && Object.hasOwn(schema.properties, name) ? schema.properties[name] : undefined
			);
			return [name, fit(declared, field, schemas)];
		})
	);
}

// How an unquoted number or boolean is stored, without its case; null for other text.
function stored(text: string): string | null {
	if (/^(true|false)$/i.test(text)) return text.toLowerCase();
	return /^[+-]?(\d+\.?\d*|\.\d+)$/.test(text) ? text.replace(/^\+/, '').replace(/^(-?)0+(?=\d)/, '$1') : null;
}

// A text const written without quotes may have lost its form: 0917 is stored as "917" and true as "True". The schema's own
// example, default or enum may still show it.
function textConstant(schema: Schema, text: string): string {
	const plain = stored(text);
	const others = [schema.example, schema.default, ...(schema.examples ?? []), ...(schema.enum ?? [])].filter(
		(value) => typeof value === 'string'
	);
	if (plain === null || others.includes(text)) return text;
	return others.find((other) => stored(other) === plain) ?? (/^(True|False)$/.test(text) ? plain : text);
}

// The spec is stored with every const as text: 1 as "1" and true as "True". The type says what it was.
function constant(schema: Schema): unknown {
	if (typeof schema.const !== 'string') return schema.const;
	const type = types(schema).join();
	if (type === 'string') return textConstant(schema, schema.const);
	if (type === 'integer' || type === 'number') return Number(schema.const);
	return type === 'boolean' ? schema.const.toLowerCase() === 'true' : schema.const;
}

function draft(schema: Schema | undefined, schemas: Record<string, unknown>, seen: string[]): unknown {
	if (!schema || typeof schema !== 'object') return null;
	// Before the $ref: OpenAPI 3.1 allows these beside one, where they are about this use of the schema. A null there only
	// says that the value may be left out, so the $ref still decides.
	const given = [
		constant(schema),
		schema.example,
		...(Array.isArray(schema.examples) ? schema.examples : []),
		...(schema.enum ?? []),
		schema.default
	].find((value) => value !== undefined && !(schema.$ref && value === null));
	if (given !== undefined) return fit([schema], given, schemas);
	if (schema.$ref) {
		const name = schema.$ref.startsWith('#/components/schemas/') ? schema.$ref.split('/').pop()! : null;
		// A schema that contains itself stops at null instead of recursing forever.
		if (!name || seen.includes(name) || !(name in schemas)) return null;
		return draft(schemas[name] as Schema, schemas, [...seen, name]);
	}
	if (schema.allOf?.length) {
		const parts = schema.allOf.map((part) => draft(part, schemas, seen));
		if (parts.every((part) => part !== null && typeof part === 'object' && !Array.isArray(part)))
			return Object.assign({}, ...parts);
		return parts.find((part) => part !== null) ?? null;
	}
	if (schema.oneOf?.length) return draft(schema.oneOf[0], schemas, seen);
	if (schema.anyOf?.length) return draft(schema.anyOf[0], schemas, seen);
	if (schema.format && schema.format in FORMATS) return FORMATS[schema.format];

	// OpenAPI 3.1 allows a list of types; the first non-null one decides.
	const type = Array.isArray(schema.type) ? schema.type.find((t) => t !== 'null') : schema.type;
	switch (type ?? (schema.properties ? 'object' : schema.items ? 'array' : undefined)) {
		case 'object':
			return Object.fromEntries(
				(schema.required ?? []).map((name) => [name, draft(schema.properties?.[name], schemas, seen)])
			);
		case 'array':
			return (schema.minItems ?? 0) > 0 ? [draft(schema.items, schemas, seen)] : [];
		case 'string':
			return 'string';
		case 'integer':
		case 'number':
			return 0;
		case 'boolean':
			return false;
		default:
			return null;
	}
}
