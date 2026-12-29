import { describe, expect, it } from 'vitest';
import { draftFromSchema } from './draft';

describe('draftFromSchema', () => {
	it('fills required properties only, resolving component refs', () => {
		const schemas = {
			VehicleCreate: {
				type: 'object',
				required: ['plate', 'status', 'owner', 'seats', 'electric', 'tags'],
				properties: {
					plate: { type: 'string' },
					status: { type: 'string', enum: ['active', 'retired'], default: 'retired' },
					owner: { $ref: '#/components/schemas/Owner' },
					seats: { type: 'integer', default: 4 },
					electric: { type: 'boolean' },
					tags: { type: 'array', items: { type: 'string' } },
					nickname: { type: 'string' }
				}
			},
			Owner: {
				type: 'object',
				required: ['id', 'email', 'since'],
				properties: {
					id: { type: 'string', format: 'uuid' },
					email: { type: 'string', format: 'email' },
					since: { type: 'string', format: 'date-time' }
				}
			}
		};
		expect(draftFromSchema({ $ref: '#/components/schemas/VehicleCreate' }, schemas)).toEqual({
			plate: 'string',
			status: 'active',
			owner: { id: '00000000-0000-4000-8000-000000000000', email: 'user@example.com', since: '2026-01-01T00:00:00Z' },
			seats: 4,
			electric: false,
			tags: []
		});
	});

	it('uses examples, merges allOf, takes the first oneOf and fills arrays that need an item', () => {
		expect(draftFromSchema({ type: 'string', example: 'ABC-123' })).toBe('ABC-123');
		expect(
			draftFromSchema({
				allOf: [
					{ type: 'object', required: ['a'], properties: { a: { type: 'number' } } },
					{ type: 'object', required: ['b'], properties: { b: { type: ['null', 'string'] } } }
				]
			})
		).toEqual({ a: 0, b: 'string' });
		expect(draftFromSchema({ oneOf: [{ type: 'integer' }, { type: 'string' }] })).toBe(0);
		expect(draftFromSchema({ type: 'array', minItems: 1, items: { type: 'integer' } })).toEqual([0]);
	});

	it('uses the first of the examples OpenAPI 3.1 lists, also beside a $ref', () => {
		const schemas = {
			City: { type: 'string', examples: ['Cebu', 'Danao'] },
			Address: { type: 'object', required: ['city'], properties: { city: { $ref: '#/components/schemas/City' } } }
		};
		const address = { $ref: '#/components/schemas/Address' };
		expect(draftFromSchema(address, schemas)).toEqual({ city: 'Cebu' });
		expect(draftFromSchema({ ...address, examples: [{ city: 'Liloan' }] }, schemas)).toEqual({ city: 'Liloan' });
		expect(draftFromSchema({ ...address, default: null }, schemas)).toEqual({ city: 'Cebu' });
		expect(draftFromSchema({ type: ['string', 'null'], default: null })).toBeNull();
		expect(draftFromSchema({ type: 'string', example: 'a', examples: ['b'] })).toBe('a');
		expect(draftFromSchema({ type: 'string', examples: ['b'], enum: ['c'], default: 'd' })).toBe('b');
		expect(draftFromSchema({ type: 'string', examples: [] })).toBe('string');
	});

	it('uses a const, stored as text, in the type of its field, and writes numbers as text where only text fits', () => {
		expect(draftFromSchema({ type: 'string', const: 'card', example: 'cash' })).toBe('card');
		expect(draftFromSchema({ type: 'string', const: '1' })).toBe('1');
		expect(draftFromSchema({ type: ['integer', 'null'], const: '1' })).toBe(1);
		expect(draftFromSchema({ type: 'boolean', const: 'False' })).toBe(false);
		expect(draftFromSchema({ type: 'string', example: 6004 })).toBe('6004');
		expect(draftFromSchema({ type: ['string', 'null'], enum: [true] })).toBe('true');
		expect(draftFromSchema({ type: ['string', 'integer'], example: 6004 })).toBe(6004);
	});

	it('writes numbers as text wherever the text type is declared, as the runner does', () => {
		const schemas = {
			City: { type: 'string' },
			Address: { type: 'object', required: ['zip'], properties: { zip: { type: 'string' }, floor: { type: 'integer' } } }
		};
		const address = { $ref: '#/components/schemas/Address' };
		const field = (a: unknown) => draftFromSchema({ type: 'object', required: ['a'], properties: { a } }, schemas);
		expect(field({ $ref: '#/components/schemas/City', example: 6004 })).toEqual({ a: '6004' });
		expect(field({ allOf: [{ $ref: '#/components/schemas/City' }], example: 6004 })).toEqual({ a: '6004' });
		expect(field({ anyOf: [{ type: 'string' }, { type: 'null' }], examples: [6004] })).toEqual({ a: '6004' });
		expect(field({ anyOf: [{ type: 'string' }, { type: 'integer' }], example: 6004 })).toEqual({ a: 6004 });
		// Inside an example for a whole object or list, also when another part of an allOf declares the field.
		expect(draftFromSchema({ ...address, example: { zip: 6004, floor: 2, other: 3, gone: null } }, schemas)).toEqual({
			zip: '6004',
			floor: 2,
			other: 3,
			gone: null
		});
		expect(draftFromSchema({ type: 'array', items: address, example: [{ zip: 6004 }] }, schemas)).toEqual([{ zip: '6004' }]);
		expect(draftFromSchema({ allOf: [address, { type: 'object', example: { zip: 6004 } }] }, schemas)).toEqual({ zip: '6004' });
	});

	it('writes a text const as the spec has it when it was stored in another form', () => {
		expect(draftFromSchema({ type: 'string', const: '917', example: '0917' })).toBe('0917');
		expect(draftFromSchema({ type: 'string', const: '917' })).toBe('917');
		expect(draftFromSchema({ type: 'string', const: '1', enum: ['01', '1'] })).toBe('1');
		expect(draftFromSchema({ type: 'string', const: 'True', default: 'true' })).toBe('true');
		expect(draftFromSchema({ type: 'string', const: 'False' })).toBe('false');
	});

	it('stops at a schema that refers to itself and at refs it cannot resolve', () => {
		const schemas = {
			Node: { type: 'object', required: ['child'], properties: { child: { $ref: '#/components/schemas/Node' } } }
		};
		expect(draftFromSchema({ $ref: '#/components/schemas/Node' }, schemas)).toEqual({ child: null });
		expect(draftFromSchema({ $ref: '#/components/schemas/Missing' }, schemas)).toBeNull();
		expect(draftFromSchema(undefined)).toBeNull();
	});
});
