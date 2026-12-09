import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import type { ChartData } from 'chart.js';
import { forkJoin } from 'rxjs';
import { ApiService } from '../../core/api.service';
import {
  CacheStats,
  MeteringStats,
  RequestRecord,
  UsageBreakdownRow,
  UsageSummary,
  UsageTimeSeriesPoint,
} from '../../core/api.models';
import { baseChartOptions, chartPalette } from '../../core/charting';
import {
  bytes,
  cacheStatusClass,
  dateTime,
  dayLabel,
  describeError,
  integer,
  money,
  percent,
  rangeForPreset,
  RangePreset,
  timeLabel,
} from '../../core/format';
import { ThemeService } from '../../core/theme.service';
import { SessionService } from '../../core/session.service';
import { Chart } from '../../shared/chart';
import { Icon } from '../../shared/icon';
import { RangePicker } from '../../shared/range-picker';

@Component({
  selector: 'app-cache-routing',
  imports: [Chart, Icon, RangePicker],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="page">
      <div class="page-header">
        <div>
          <h1>Cache &amp; routing</h1>
          <p>Exact-cache effectiveness, served-route distribution and fallback activity.</p>
        </div>
        <div class="toolbar">
          <app-range-picker [preset]="preset()" (presetChange)="changePreset($event)" />
          <button type="button" class="btn btn-sm" (click)="load()" [disabled]="loading()">
            <app-icon name="refresh" />
            Refresh
          </button>
          @if (session.canMutate()) {
            <button type="button" class="btn btn-sm btn-danger" (click)="purge()" [disabled]="purging()">
              Purge cache
            </button>
          }
        </div>
      </div>

      @if (error()) {
        <div class="error-state" role="alert">
          <p>{{ error() }}</p>
          <button type="button" class="btn btn-sm" (click)="load()">Retry</button>
        </div>
      }

      @if (purgeMessage()) {
        <div class="banner banner-warning" role="status">
          <span>{{ purgeMessage() }}</span>
          <button type="button" class="btn btn-ghost btn-sm" (click)="purgeMessage.set(null)">Dismiss</button>
        </div>
      }

      <section class="grid" aria-label="Cache metrics">
        <article class="card stat">
          <span class="stat-label">Hit ratio</span>
          <span class="stat-value">{{ percent(summary()?.cacheHitRatio) }}</span>
          <span class="stat-helper">{{ integer(summary()?.cacheHits) }} hits · {{ integer(misses()) }} misses</span>
        </article>
        <article class="card stat">
          <span class="stat-label">Cache savings</span>
          <span class="stat-value">{{ money(summary()?.costAvoidedUsd) }}</span>
          <span class="stat-helper">{{ integer(summary()?.tokensSaved) }} tokens saved</span>
        </article>
        <article class="card stat">
          <span class="stat-label">Entries in store</span>
          <span class="stat-value">{{ integer(stats()?.entries) }}</span>
          <span class="stat-helper">{{ bytes(stats()?.approximateBytes) }} approximate</span>
        </article>
        <article class="card stat">
          <span class="stat-label">Store errors</span>
          <span class="stat-value">{{ integer(stats()?.errors) }}</span>
          <span class="stat-helper">{{ stats()?.provider ?? '—' }} · fail-open</span>
        </article>
        <article class="card stat">
          <span class="stat-label">Bypasses</span>
          <span class="stat-value">{{ integer(stats()?.bypasses) }}</span>
          <span class="stat-helper">Ineligible requests</span>
        </article>
        <article class="card stat">
          <span class="stat-label">Metering writer</span>
          <span class="stat-value">{{ integer(metering()?.written) }}</span>
          <span class="stat-helper">
            {{ integer(metering()?.dropped) }} dropped · {{ integer(metering()?.failed) }} failed
          </span>
        </article>
      </section>

      <p class="small muted stats-note">
        Hit ratio and savings cover the selected window. Entries, store errors and bypasses are
        process-lifetime counters from the cache store.
      </p>

      <div class="split">
        <section class="card split-main" aria-labelledby="hit-heading">
          <div class="card-header">
            <h2 id="hit-heading">Cache hit ratio over time</h2>
          </div>
          <div class="card-body">
            @if (series().length === 0) {
              <div class="empty">No requests in this window.</div>
            } @else {
              <app-chart type="line" [data]="hitChart()" [options]="lineOptions()" />
            }
          </div>
        </section>

        <section class="card split-side" aria-labelledby="route-heading">
          <div class="card-header">
            <h2 id="route-heading">Route distribution</h2>
          </div>
          <div class="card-body">
            @if (routes().length === 0) {
              <div class="empty">No served routes yet.</div>
            } @else {
              <app-chart type="doughnut" [data]="routeChart()" [options]="doughnutOptions()" [square]="true" />
            }
          </div>
        </section>
      </div>

      <div class="split">
        <section class="card split-main" aria-labelledby="fallback-heading">
          <div class="card-header">
            <h2 id="fallback-heading">Fallbacks</h2>
            <span class="badge" [class]="fallbackCount() > 0 ? 'badge-warning' : 'badge-success'">
              {{ integer(fallbackCount()) }} in recent requests
            </span>
          </div>
          @if (fallbackRows().length === 0) {
            <div class="empty">No fallbacks in the recent request sample.</div>
          } @else {
            <div class="table-wrap">
              <table class="table">
                <thead>
                  <tr>
                    <th scope="col">Time</th>
                    <th scope="col">From</th>
                    <th scope="col">Served</th>
                    <th scope="col">Reason</th>
                    <th scope="col" class="num">Cost</th>
                  </tr>
                </thead>
                <tbody>
                  @for (row of fallbackRows(); track row.id) {
                    <tr>
                      <td>{{ dateTime(row.createdAt) }}</td>
                      <td class="mono">{{ row.fallbackFrom }}</td>
                      <td class="mono">{{ row.servedDeployment }}</td>
                      <td>{{ row.routeReason ?? '—' }}</td>
                      <td class="num">{{ money(row.costUsd) }}</td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          }
        </section>

        <section class="card split-side" aria-labelledby="reasons-heading">
          <div class="card-header">
            <h2 id="reasons-heading">Route reasons</h2>
          </div>
          <div class="card-body">
            @if (reasonRows().length === 0) {
              <div class="empty">No routing reasons recorded.</div>
            } @else {
              <ul class="reason-list">
                @for (row of reasonRows(); track row.key) {
                  <li>
                    <span class="mono">{{ row.key }}</span>
                    <span class="badge badge-neutral">{{ integer(row.count) }}</span>
                  </li>
                }
              </ul>
            }
          </div>
        </section>
      </div>
    </div>
  `,
  styles: [
    `
      .reason-list {
        list-style: none;
        margin: 0;
        padding: 0;
        display: flex;
        flex-direction: column;
        gap: var(--space-2);
      }
      .reason-list li {
        display: flex;
        align-items: center;
        justify-content: space-between;
        gap: var(--space-2);
        padding: var(--space-2) var(--space-3);
        border-radius: var(--radius-md);
        background: var(--bg-subtle);
        font-size: var(--text-xs);
      }
      .stats-note {
        margin: 0;
      }
    `,
  ],
})
export class CacheRoutingPage {
  private readonly api = inject(ApiService);
  private readonly theme = inject(ThemeService);
  readonly session = inject(SessionService);

  readonly preset = signal<RangePreset>('24h');
  readonly loading = signal(false);
  readonly purging = signal(false);
  readonly error = signal<string | null>(null);
  readonly purgeMessage = signal<string | null>(null);
  readonly stats = signal<CacheStats | null>(null);
  readonly metering = signal<MeteringStats | null>(null);
  readonly summary = signal<UsageSummary | null>(null);
  readonly series = signal<UsageTimeSeriesPoint[]>([]);
  readonly routes = signal<UsageBreakdownRow[]>([]);
  readonly recent = signal<RequestRecord[]>([]);

  readonly integer = integer;
  readonly money = money;
  readonly percent = percent;
  readonly bytes = bytes;
  readonly dateTime = dateTime;

  readonly fallbackCount = computed(() => this.recent().filter((row) => !!row.fallbackFrom).length);

  readonly misses = computed(() => {
    const value = this.summary();
    return value ? Math.max(0, value.requests - value.cacheHits) : 0;
  });
  readonly fallbackRows = computed(() =>
    this.recent()
      .filter((row) => !!row.fallbackFrom)
      .slice(0, 10),
  );

  readonly reasonRows = computed(() => {
    const counts = new Map<string, number>();
    for (const row of this.recent()) {
      const reason = row.routeReason ?? 'none';
      counts.set(reason, (counts.get(reason) ?? 0) + 1);
    }
    return [...counts.entries()]
      .map(([key, count]) => ({ key, count }))
      .sort((a, b) => b.count - a.count)
      .slice(0, 8);
  });

  readonly hitChart = computed<ChartData<'line'>>(() => {
    this.theme.theme();
    const palette = chartPalette();
    const points = this.series();
    return {
      labels: points.map((point) =>
        this.preset() === '24h' ? timeLabel(point.bucketStart) : dayLabel(point.bucketStart),
      ),
      datasets: [
        {
          label: 'Hit ratio (%)',
          data: points.map((point) =>
            point.requests > 0 ? (point.cacheHits / point.requests) * 100 : 0,
          ),
          borderColor: palette.success,
          backgroundColor: palette.success,
          borderWidth: 2,
          pointRadius: 0,
          tension: 0.35,
        },
      ],
    };
  });

  readonly routeChart = computed<ChartData<'doughnut'>>(() => {
    this.theme.theme();
    const palette = chartPalette();
    return {
      labels: this.routes().map((row) => row.key),
      datasets: [
        {
          data: this.routes().map((row) => row.requests),
          backgroundColor: this.routes().map(
            (_, index) => palette.series[index % palette.series.length],
          ),
          borderWidth: 0,
          hoverOffset: 6,
        },
      ],
    };
  });

  readonly lineOptions = computed(() => {
    this.theme.theme();
    return baseChartOptions('line');
  });

  readonly doughnutOptions = computed(() => {
    this.theme.theme();
    return baseChartOptions('doughnut');
  });

  constructor() {
    this.load();
  }

  changePreset(preset: RangePreset): void {
    this.preset.set(preset);
    this.load();
  }

  load(): void {
    const range = rangeForPreset(this.preset());
    this.loading.set(true);
    this.error.set(null);

    forkJoin({
      stats: this.api.cacheStats(),
      metering: this.api.metering(),
      summary: this.api.summary(range),
      series: this.api.timeSeries(range, this.preset() === '24h' ? 'hour' : 'day'),
      routes: this.api.breakdown(range, 'model'),
      recent: this.api.requests(
        { from: range.from.toISOString(), to: range.to.toISOString() },
        null,
        200,
      ),
    }).subscribe({
      next: (result) => {
        this.stats.set(result.stats);
        this.metering.set(result.metering);
        this.summary.set(result.summary);
        this.series.set(result.series);
        this.routes.set(result.routes);
        this.recent.set(result.recent.data);
        this.loading.set(false);
      },
      error: (error) => {
        this.error.set(describeError(error));
        this.loading.set(false);
      },
    });
  }

  purge(): void {
    if (!window.confirm('Purge every exact-cache entry? This cannot be undone.')) {
      return;
    }

    this.purging.set(true);
    this.api.purgeCache().subscribe({
      next: (result) => {
        this.purgeMessage.set(`Purged ${result.purged} cache entries.`);
        this.purging.set(false);
        this.load();
      },
      error: (error) => {
        this.purgeMessage.set(describeError(error));
        this.purging.set(false);
      },
    });
  }

  cacheClass(status: string): string {
    return cacheStatusClass(status);
  }
}
