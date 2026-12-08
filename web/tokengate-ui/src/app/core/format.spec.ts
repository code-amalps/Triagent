import { describe, expect, it } from 'vitest';
import {
  bucketForPreset,
  cacheStatusClass,
  describeError,
  money,
  percent,
  rangeForPreset,
} from './format';

describe('format helpers', () => {
  it('formats money and percentages', () => {
    expect(money(1.5)).toContain('1.50');
    expect(percent(0.9123)).toBe('91.2%');
  });

  it('maps cache statuses to badge classes', () => {
    expect(cacheStatusClass('HIT-EXACT')).toBe('badge-success');
    expect(cacheStatusClass('HIT-SEMANTIC')).toBe('badge-success');
    expect(cacheStatusClass('BYPASS')).toBe('badge-neutral');
    expect(cacheStatusClass('MISS')).toBe('badge-info');
  });

  it('builds range presets relative to a fixed clock', () => {
    const now = new Date('2026-05-10T12:00:00Z');
    const day = rangeForPreset('24h', now);
    expect(day.to.toISOString()).toBe('2026-05-10T12:00:00.000Z');
    expect(day.from.toISOString()).toBe('2026-05-09T12:00:00.000Z');
    expect(bucketForPreset('24h')).toBe('hour');
    expect(bucketForPreset('7d')).toBe('day');
  });

  it('explains auth and connectivity failures', () => {
    expect(describeError({ status: 401 })).toContain('Not authorized');
    expect(describeError({ status: 0 })).toContain('Cannot reach');
    expect(describeError({ error: { error: 'invalid_budget' } })).toBe('invalid_budget');
  });
});
