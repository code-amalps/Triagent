import { formatCost, formatDurationMs, formatTokens, elapsedBetween, shortId } from './format';
import { formatRedactedJson, redactSensitiveText } from './redacted-json.pipe';
import { statusTone } from './status-chip';

describe('redacted JSON view', () => {
  it('masks emails and phone numbers while preserving dates and structure', () => {
    const value = {
      customerEmail: 'ana.silva@example.test',
      phone: '+1 (555) 123-4567',
      alternate: '555-987-6543',
      createdAt: '2026-12-09T09:15:00Z',
      orderId: 'acme-retail-ord-001',
    };
    const output = formatRedactedJson(value);

    expect(output).toContain('[redacted-email]');
    expect(output).toContain('[redacted-phone]');
    expect(output).not.toContain('ana.silva@example.test');
    expect(output).not.toContain('555-123-4567');
    expect(output).not.toContain('555-987-6543');
    expect(output).toContain('2026-12-09T09:15:00Z');
    expect(output).toContain('acme-retail-ord-001');
    expect(output).toContain('\n');
  });

  it('handles empty values and redacts plain text', () => {
    expect(formatRedactedJson(undefined)).toBe('');
    expect(formatRedactedJson(null)).toBe('null');
    expect(redactSensitiveText('Contact a.person@example.test or 555 123 4567.')).toBe('Contact [redacted-email] or [redacted-phone].');
  });
});

describe('format helpers', () => {
  it('formats durations, tokens, costs and ids for the console', () => {
    expect(formatDurationMs(420)).toBe('420 ms');
    expect(formatDurationMs(1500)).toBe('1.5 s');
    expect(formatDurationMs(65000)).toBe('1m 5s');
    expect(formatDurationMs(null)).toBe('-');
    expect(elapsedBetween('2026-12-24T10:00:00Z', '2026-12-24T10:00:02Z')).toBe('2.0 s');
    expect(elapsedBetween('2026-12-24T10:00:00Z', null)).toBe('-');
    expect(formatTokens(1234)).toBe('1,234');
    expect(formatTokens(null)).toBe('-');
    expect(formatCost(0.0125)).toBe('$0.0125');
    expect(formatCost('0')).toBe('$0.0000');
    expect(shortId('1234567890abcdef')).toBe('12345678');
    expect(shortId(null)).toBe('-');
  });

  it('maps statuses to semantic tones', () => {
    expect(statusTone('Succeeded')).toBe('good');
    expect(statusTone('AwaitingApproval')).toBe('warning');
    expect(statusTone('Failed')).toBe('danger');
    expect(statusTone('Running')).toBe('info');
    expect(statusTone('Cancelled')).toBe('neutral');
  });
});
