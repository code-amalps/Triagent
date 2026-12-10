import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { forkJoin } from 'rxjs';
import type { ChartData } from 'chart.js';
import { ApiService } from '../../core/api.service';
import {
  UsageBreakdownRow,
  UsageSummary,
  UsageTimeSeriesPoint,
} from '../../core/api.models';
import { baseChartOptions, chartPalette } from '../../core/charting';
import { saveDownload } from '../../core/download';
import {
  bucketForPreset,
  compact,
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
import { Chart } from '../../shared/chart';
import { Icon } from '../../shared/icon';
import { RangePicker } from '../../shared/range-picker';

@Component({
  selector: 'app-overview',
  imports: [Chart, Icon, RangePicker],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="page">
      <div class="page-header">
        <div>
          <h1>Overview</h1>
          <p>Spend, tokens, requests and cache savings across the selected window.</p>
        </div>
        <div class="toolbar">
          <app-range-picker [preset]="preset()" (presetChange)="changePreset($event)" />
          <button type="button" class="btn btn-sm" (click)="load()" [disabled]="loading()">
            <app-icon name="refresh" />
            Refresh
          </button>
          <button
            type="button"
            class="btn btn-sm"
            title="Download the current window as CSV"
            (click)="exportUsage('csv')"
            [disabled]="exporting()"
          >
            <app-icon name="download" />
            CSV
          </button>
          <button
            type="button"
            class="btn btn-sm"
            title="Download the current window as JSON"
            (click)="exportUsage('json')"
            [disabled]="exporting()"
          >
            <app-icon name="download" />
            JSON
          </button>
        </div>
      </div>

      @if (error()) {
        <div class="error-state" role="alert">
          <p>{{ error() }}</p>
          <button type="button" class="btn btn-sm" (click)="load()">Retry</button>
        </div>
      }

      <section class="grid" aria-label="Key metrics">
        <article class="card stat">
          <span class="stat-label">Requests</span>
          <span class="stat-value">{{ integer(summary()?.requests) }}</span>
          <span class="stat-helper">{{ rangeLabel() }}</span>
        </article>
        <article class="card stat">
          <span class="stat-label">Spend</span>
          <span class="stat-value">{{ money(summary()?.costUsd) }}</span>
          <span class="stat-helper">Provider cost in USD</span>
        </article>
        <article class="card stat">
          <span class="stat-label">Tokens</span>
          <span class="stat-value">{{ compact(tokens()) }}</span>
          <span class="stat-helper">
            {{ compact(summary()?.promptTokens) }} prompt ·
            {{ compact(summary()?.completionTokens) }} completion
          </span>
        </article>
        <article class="card stat">
          <span class="stat-label">Cache hit ratio</span>
          <span class="stat-value">{{ percent(summary()?.cacheHitRatio) }}</span>
          <span class="stat-helper">{{ integer(summary()?.cacheHits) }} cache hits</span>
        </article>
        <article class="card stat">
          <span class="stat-label">Estimated savings</span>
          <span class="stat-value">{{ money(summary()?.costAvoidedUsd) }}</span>
          <span class="stat-helper">{{ integer(summary()?.tokensSaved) }} tokens saved</span>
        </article>
        <article class="card stat">
          <span class="stat-label">Window</span>
          <span class="stat-value">{{ presetLabel() }}</span>
          <span class="stat-helper">UTC buckets · {{ bucket() }} granularity</span>
        </article>
      </section>

      @if (loading() && !summary()) {
        <div class="card"><div class="loading">Loading usage…</div></div>
      } @else {
        <div class="split">
          <section class="card split-main" aria-labelledby="traffic-heading">
            <div class="card-header">
              <h2 id="traffic-heading">Requests &amp; cache hits</h2>
            </div>
            <div class="card-body">
              @if (series().length === 0) {
                <div class="empty">No requests in this window. Seed demo traffic to populate the dashboard.</div>
              } @else {
                <app-chart type="line" [data]="trafficChart()" [options]="chartOptions()" />
              }
            </div>
          </section>

          <section class="card split-side" aria-labelledby="apps-heading">
            <div class="card-header">
              <h2 id="apps-heading">Top apps</h2>
              <span class="badge badge-neutral">by cost</span>
            </div>
            <div class="card-body">
              @if (topApps().length === 0) {
                <div class="empty">No app attribution yet.</div>
              } @else {
                <ul class="rank-list">
                  @for (row of topApps(); track row.key; let i = $index) {
                    <li>
                      <span class="rank-index">{{ i + 1 }}</span>
                      <div class="rank-body">
                        <div class="rank-row">
                          <span class="rank-name">{{ row.key }}</span>
                          <span class="rank-value">{{ money(row.costUsd) }}</span>
                        </div>
                        <div class="progress"><span [style.width.%]="share(row)"></span></div>
                        <span class="small tertiary">{{ integer(row.requests) }} requests</span>
                      </div>
                    </li>
                  }
                </ul>
              }
            </div>
          </section>
        </div>

        <div class="split">
          <section class="card split-main" aria-labelledby="spend-heading">
            <div class="card-header">
              <h2 id="spend-heading">Spend over time</h2>
            </div>
            <div class="card-body">
              @if (series().length === 0) {
                <div class="empty">No spend recorded in this window.</div>
              } @else {
                <app-chart type="line" [data]="spendChart()" [options]="chartOptions()" />
              }
            </div>
          </section>

          <section class="card split-side" aria-labelledby="teams-heading">
            <div class="card-header">
              <h2 id="teams-heading">Top teams</h2>
              <span class="badge badge-neutral">by cost</span>
            </div>
            <div class="card-body">
              @if (topTeams().length === 0) {
                <div class="empty">No team attribution yet.</div>
              } @else {
                <ul class="rank-list">
                  @for (row of topTeams(); track row.key; let i = $index) {
                    <li>
                      <span class="rank-index">{{ i + 1 }}</span>
                      <div class="rank-body">
                        <div class="rank-row">
                          <span class="rank-name">{{ row.key }}</span>
                          <span class="rank-value">{{ money(row.costUsd) }}</span>
                        </div>
                        <div class="progress"><span [style.width.%]="share(row)"></span></div>
                        <span class="small tertiary">{{ integer(row.requests) }} requests</span>
                      </div>
                    </li>
                  }
                </ul>
              }
            </div>
          </section>
        </div>
      }
    </div>
  `,
  styles: [
    `
      .rank-list {
        list-style: none;
        margin: 0;
        padding: 0;
        display: flex;
        flex-direction: column;
        gap: var(--space-4);
      }
      .rank-list li {
        display: flex;
        gap: var(--space-3);
      }
      .rank-index {
        flex: 0 0 1.4rem;
        height: 1.4rem;
        display: grid;
        place-items: center;
        border-radius: var(--radius-full);
        background: var(--bg-inset);
        color: var(--text-secondary);
        font-size: 0.7rem;
        font-weight: 600;
      }
      .rank-body {
        flex: 1;
        min-width: 0;
        display: flex;
        flex-direction: column;
        gap: 0.3rem;
      }
      .rank-row {
        display: flex;
        justify-content: space-between;
        gap: var(--space-2);
        font-size: var(--text-xs);
      }
      .rank-name {
        font-weight: 500;
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
      }
      .rank-value {
        font-variant-numeric: tabular-nums;
        color: var(--text-secondary);
      }
    `,
  ],
})
export class OverviewPage {
  private readonly api = inject(ApiService);
  private readonly theme = inject(ThemeService);

  readonly preset = signal<RangePreset>('24h');
  readonly loading = signal(false);
  readonly exporting = signal(false);
  readonly error = signal<string | null>(null);
  readonly summary = signal<UsageSummary | null>(null);
  readonly series = signal<UsageTimeSeriesPoint[]>([]);
  readonly apps = signal<UsageBreakdownRow[]>([]);
  readonly teams = signal<UsageBreakdownRow[]>([]);

  readonly integer = integer;
  readonly compact = compact;
  readonly money = money;
  readonly percent = percent;

  readonly tokens = computed(() => {
    const value = this.summary();
    return (value?.promptTokens ?? 0) + (value?.completionTokens ?? 0);
  });

  readonly bucket = computed(() => bucketForPreset(this.preset()));

  readonly topApps = computed(() => this.apps().slice(0, 5));
  readonly topTeams = computed(() => this.teams().slice(0, 5));

  readonly rangeLabel = computed(() => {
    const range = rangeForPreset(this.preset());
    const formatter = new Intl.DateTimeFormat(undefined, {
      month: 'short',
      day: '2-digit',
      hour: '2-digit',
      minute: '2-digit',
    });
    return `${formatter.format(range.from)} – ${formatter.format(range.to)}`;
  });

  readonly presetLabel = computed(() =>
    this.preset() === '24h' ? 'Last 24h' : this.preset() === '7d' ? 'Last 7 days' : 'Last 30 days',
  );

  readonly chartOptions = computed(() => {
    this.theme.theme();
    return baseChartOptions('line');
  });

  readonly trafficChart = computed<ChartData<'line'>>(() => {
    this.theme.theme();
    const palette = chartPalette();
    const points = this.series();
    return {
      labels: points.map((point) => this.label(point.bucketStart)),
      datasets: [
        {
          label: 'Requests',
          data: points.map((point) => point.requests),
          borderColor: palette.accent,
          backgroundColor: palette.accent,
          borderWidth: 2,
          pointRadius: 0,
          tension: 0.35,
        },
        {
          label: 'Cache hits',
          data: points.map((point) => point.cacheHits),
          borderColor: palette.success,
          backgroundColor: palette.success,
          borderWidth: 2,
          pointRadius: 0,
          tension: 0.35,
        },
      ],
    };
  });

  readonly spendChart = computed<ChartData<'line'>>(() => {
    this.theme.theme();
    const palette = chartPalette();
    const points = this.series();
    return {
      labels: points.map((point) => this.label(point.bucketStart)),
      datasets: [
        {
          label: 'Cost (USD)',
          data: points.map((point) => point.costUsd),
          borderColor: palette.info,
          backgroundColor: palette.info,
          borderWidth: 2,
          pointRadius: 0,
          tension: 0.35,
        },
      ],
    };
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
      summary: this.api.summary(range),
      series: this.api.timeSeries(range, bucketForPreset(this.preset())),
      apps: this.api.breakdown(range, 'app'),
      teams: this.api.breakdown(range, 'team'),
    }).subscribe({
      next: (result) => {
        this.summary.set(result.summary);
        this.series.set(result.series);
        this.apps.set(result.apps);
        this.teams.set(result.teams);
        this.loading.set(false);
      },
      error: (error) => {
        this.error.set(describeError(error));
        this.loading.set(false);
      },
    });
  }

  exportUsage(format: 'csv' | 'json'): void {
    const range = rangeForPreset(this.preset());
    this.exporting.set(true);
    this.error.set(null);
    this.api.exportUsage(range, format).subscribe({
      next: (response) => {
        saveDownload(response, `tokengate-usage.${format}`);
        this.exporting.set(false);
      },
      error: (error) => {
        this.error.set(describeError(error));
        this.exporting.set(false);
      },
    });
  }

  share(row: UsageBreakdownRow): number {
    const max = this.topApps().length && this.topApps()[0].costUsd;
    const top = Math.max(max, this.topTeams()[0]?.costUsd ?? 0, 0.000001);
    return Math.max(2, Math.round((row.costUsd / top) * 100));
  }

  private label(bucketStart: string): string {
    return this.preset() === '24h' ? timeLabel(bucketStart) : dayLabel(bucketStart);
  }
}
