import { TestBed } from '@angular/core/testing';
import { describe, expect, it } from 'vitest';
import { of } from 'rxjs';
import { ApiService } from '../../core/api.service';
import { UsageBreakdownRow, UsageSummary, UsageTimeSeriesPoint } from '../../core/api.models';
import { OverviewPage } from './overview';

const summary: UsageSummary = {
  requests: 12,
  promptTokens: 100,
  completionTokens: 40,
  costUsd: 0.42,
  cacheHits: 5,
  cacheHitRatio: 5 / 12,
  tokensSaved: 80,
  costAvoidedUsd: 0.21,
  internalRequests: 0,
  internalCostUsd: 0,
};

const series: UsageTimeSeriesPoint[] = [
  { bucketStart: '2026-05-10T10:00:00Z', requests: 7, promptTokens: 60, completionTokens: 20, costUsd: 0.2, cacheHits: 3 },
  { bucketStart: '2026-05-10T11:00:00Z', requests: 5, promptTokens: 40, completionTokens: 20, costUsd: 0.22, cacheHits: 2 },
];

const apps: UsageBreakdownRow[] = [
  { key: 'support', requests: 8, promptTokens: 70, completionTokens: 30, costUsd: 0.3 },
  { key: 'search', requests: 4, promptTokens: 30, completionTokens: 10, costUsd: 0.12 },
];

const teams: UsageBreakdownRow[] = [
  { key: 'team-a', requests: 12, promptTokens: 100, completionTokens: 40, costUsd: 0.42 },
];

describe('OverviewPage', () => {
  it('maps summary and time-series data into stat and chart signals', async () => {
    const api = {
      summary: () => of(summary),
      timeSeries: () => of(series),
      breakdown: (_range: unknown, by: string) => of(by === 'app' ? apps : teams),
    } as unknown as ApiService;

    await TestBed.configureTestingModule({
      imports: [OverviewPage],
      providers: [{ provide: ApiService, useValue: api }],
    }).compileComponents();

    const fixture = TestBed.createComponent(OverviewPage);
    await fixture.whenStable();
    const page = fixture.componentInstance;

    expect(page.summary()?.requests).toBe(12);
    expect(page.tokens()).toBe(140);

    expect(page.trafficChart().datasets[0].data).toEqual([7, 5]);
    expect(page.trafficChart().datasets[1].data).toEqual([3, 2]);
    expect(page.spendChart().datasets[0].data).toEqual([0.2, 0.22]);

    expect(page.topApps().map((row) => row.key)).toEqual(['support', 'search']);
    expect(page.topTeams().map((row) => row.key)).toEqual(['team-a']);
  });
});
