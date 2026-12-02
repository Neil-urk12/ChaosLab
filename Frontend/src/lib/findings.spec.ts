import { describe, expect, it } from 'vitest';
import type { RunFinding } from './api';
import { findingCategory, findingDetail, findingsCsv, severityCounts } from './findings';

const finding: RunFinding = {
	id: '1', severity: 'Critical', outcome: 'Failed', pattern: 'Idempotency', category: null, httpMethod: 'POST', path: '/payments', executionId: 'e1', scenarioId: 's1',
	scenarioType: 'DuplicateRequest', summary: 'Duplicate charge, "twice"', evidence: {},
	recommendation: { title: 'Keys', text: '=HYPERLINK("x")' }
};

describe('findings', () => {
	it('derives category and detail from the scenario, falling back to pattern', () => {
		expect(findingCategory(finding)).toBe('Idempotency');
		expect(findingCategory({ ...finding, scenarioType: null, pattern: 'Retry' })).toBe('Retry');
		// A dependency failure's fallback finding is scored under its own category, not the scenario's.
		const fallback = { ...finding, scenarioType: 'DnsFailure', pattern: 'Fallback', category: 'GracefulDegradation', outcome: 'Passed' } as const;
		expect(findingCategory(fallback)).toBe('Graceful degradation');
		expect(findingDetail(finding)).toBe('Duplicate request');
		expect(findingDetail({ ...finding, evidence: { detail: 'Latency +3000 ms' } })).toBe('Latency +3000 ms');
	});

	it('counts failed and degraded findings by severity, worst first, beside the score', () => {
		const at = (severity: RunFinding['severity'], outcome: RunFinding['outcome']) => ({ ...finding, severity, outcome });
		expect(severityCounts([at('High', 'Failed'), at('Critical', 'Failed'), at('High', 'Failed'), at('Medium', 'Degraded'),
			at('Info', 'Passed'), at('Info', 'Inconclusive')]))
			.toEqual([{ severity: 'Critical', count: 1 }, { severity: 'High', count: 2 }, { severity: 'Medium', count: 1 }]);
		expect(severityCounts([at('Info', 'Passed')])).toEqual([]);
	});

	it('quotes CSV cells and defuses formulas', () => {
		const [, row] = findingsCsv([finding]).split('\r\n');
		expect(row).toBe('Critical,Fail,POST,/payments,Idempotency,"Duplicate charge, ""twice""","\'=HYPERLINK(""x"")"');
		const [, tabbed] = findingsCsv([{ ...finding, summary: '\t=1+1', recommendation: null }]).split('\r\n');
		expect(tabbed).toBe('Critical,Fail,POST,/payments,Idempotency,\'\t=1+1,');
	});
});
