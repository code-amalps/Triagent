import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import type { ChartData } from 'chart.js';
import { ApiService, RequestFilter } from '../../core/api.service';
import { RequestRecord, UsageBreakdownRow } from '../../core/api.models';
import { baseChartOptions, chartPalette } from '../../core/charting';
import {
  cacheStatusClass,
  dateTime,
  describeError,
  integer,
  money,
  percentPoints,
  rangeForPreset,
  RangePreset,
} from '../../core/format';
import { ThemeService } from '../../core/theme.service';
import { Chart } from '../../shared/chart';
import { Icon } from '../../shared/icon';
import { RangePicker } from '../../shared/range-picker';

type Dimension = 'team' | 'app' | 'feature' | 'model';

@Component({
  selector: 'app-spend',
  imports: [Chart, Icon, RangePicker],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="page">
      <div class="page-header">
        <div>
          <h1>Spend breakdown</h1>
          <p>Attribute cost by team, app, feature or served model and drill into individual requests.</p>
        </div>
        <div class="toolbar">
          <app-range-picker [preset]="preset()" (presetChange)="changePreset($event)" />
          <label class="field compact-field">
            <span class="small muted">Dimension</span>
            <select class="select" [value]="dimension()" (change)="changeDimension($any($event.target).value)">
              <option value="team">Team</option>
              <option value="app">App</option>
              <option value="feature">Feature</option>
              <option value="model">Served model</option>
            </select>
          </label>
          <button type="button" class="btn btn-sm" (click)="load()" [disabled]="loading()">
            <app-icon name="refresh" />
            Refresh
          </button>
        </div>
      </div>

      @if (error()) {
        <div class="error-state" role="alert">
          <p>{{ error() }}</p>
          <button type="button" class="btn btn-sm" (click)="load()">Retry</button>
        </div>
      }

      <div class="split">
        <section class="card split-main" aria-labelledby="spend-chart-heading">
          <div class="card-header">
            <h2 id="spend-chart-heading">Cost by {{ dimensionLabel() }}</h2>
            <span class="badge badge-neutral">{{ money(totalCost()) }} total</span>
          </div>
          <div class="card-body">
            @if (rows().length === 0) {
              <div class="empty">No spend for this dimension in the selected window.</div>
            } @else {
              <app-chart type="bar" [data]="chart()" [options]="options()" />
            }
          </div>
        </section>

        <section class="card split-side" aria-labelledby="spend-summary-heading">
          <div class="card-header">
            <h2 id="spend-summary-heading">Summary</h2>
          </div>
          <div class="card-body stack">
            <div>
              <span class="stat-label">Total cost</span>
              <div class="stat-value">{{ money(totalCost()) }}</div>
            </div>
            <div class="dl">
              <dt>Requests</dt>
              <dd>{{ integer(totalRequests()) }}</dd>
              <dt>Prompt tokens</dt>
              <dd>{{ integer(totalPrompt()) }}</dd>
              <dt>Completion tokens</dt>
              <dd>{{ integer(totalCompletion()) }}</dd>
              <dt>Groups</dt>
              <dd>{{ rows().length }}</dd>
            </div>
            <p class="small muted">
              Select a row in the table to inspect the latest requests attributed to that value.
            </p>
          </div>
        </section>
      </div>

      <section class="card" aria-labelledby="spend-table-heading">
        <div class="card-header">
          <h2 id="spend-table-heading">{{ dimensionLabel() }} detail</h2>
        </div>
        @if (rows().length === 0) {
          <div class="empty">Nothing to show yet.</div>
        } @else {
          <div class="table-wrap">
            <table class="table">
              <thead>
                <tr>
                  <th scope="col">{{ dimensionLabel() }}</th>
                  <th scope="col" class="num">Requests</th>
                  <th scope="col" class="num">Prompt</th>
                  <th scope="col" class="num">Completion</th>
                  <th scope="col" class="num">Cost</th>
                  <th scope="col" class="num">Share</th>
                  <th scope="col"><span class="sr-only">Actions</span></th>
                </tr>
              </thead>
              <tbody>
                @for (row of rows(); track row.key) {
                  <tr>
                    <td class="mono">{{ row.key }}</td>
                    <td class="num">{{ integer(row.requests) }}</td>
                    <td class="num">{{ integer(row.promptTokens) }}</td>
                    <td class="num">{{ integer(row.completionTokens) }}</td>
                    <td class="num">{{ money(row.costUsd) }}</td>
                    <td class="num">{{ share(row) }}</td>
                    <td class="num">
                      <button type="button" class="btn btn-ghost btn-sm" (click)="drill(row)">
                        View
                      </button>
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        }
      </section>
    </div>

    @if (selected()) {
      <div class="drawer-backdrop" (click)="closeDrill()"></div>
      <aside class="drawer" role="dialog" aria-modal="true" aria-labelledby="drill-title">
        <div class="drawer-header">
          <div>
            <span class="overline">{{ dimensionLabel() }}</span>
            <h2 id="drill-title">{{ selected()!.key }}</h2>
          </div>
          <button type="button" class="btn btn-ghost btn-sm" (click)="closeDrill()" aria-label="Close">
            <app-icon name="close" />
          </button>
        </div>
        <div class="drawer-body">
          <div class="dl">
            <dt>Requests</dt>
            <dd>{{ integer(selected()!.requests) }}</dd>
            <dt>Cost</dt>
            <dd>{{ money(selected()!.costUsd) }}</dd>
            <dt>Share of window</dt>
            <dd>{{ share(selected()!) }}</dd>
          </div>

          @if (drillLoading()) {
            <div class="loading">Loading requests…</div>
          } @else if (drillRecords().length === 0) {
            <div class="empty">No recent requests to show.</div>
          } @else {
            <div class="table-wrap">
              <table class="table">
                <thead>
                  <tr>
                    <th scope="col">Time</th>
                    <th scope="col">App</th>
                    <th scope="col">Model</th>
                    <th scope="col">Cache</th>
                    <th scope="col" class="num">Cost</th>
                  </tr>
                </thead>
                <tbody>
                  @for (record of drillRecords(); track record.id) {
                    <tr>
                      <td>{{ dateTime(record.createdAt) }}</td>
                      <td>{{ record.app ?? '—' }}</td>
                      <td class="mono">{{ record.servedDeployment ?? record.requestedModel }}</td>
                      <td><span class="badge" [class]="cacheClass(record.cacheStatus)">{{ record.cacheStatus }}</span></td>
                      <td class="num">{{ money(record.costUsd) }}</td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          }
        </div>
        <div class="drawer-footer">
          <button type="button" class="btn btn-sm" (click)="closeDrill()">Close</button>
        </div>
      </aside>
    }
  `,
  styles: [
    `
      .compact-field {
        min-width: 9rem;
      }
      .sr-only {
        position: absolute;
        width: 1px;
        height: 1px;
        overflow: hidden;
        clip: rect(0 0 0 0);
        white-space: nowrap;
      }
    `,
  ],
})
export class SpendPage {
  private readonly api = inject(ApiService);
  private readonly theme = inject(ThemeService);

  readonly preset = signal<RangePreset>('24h');
  readonly dimension = signal<Dimension>('app');
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  readonly rows = signal<UsageBreakdownRow[]>([]);
  readonly selected = signal<UsageBreakdownRow | null>(null);
  readonly drillRecords = signal<RequestRecord[]>([]);
  readonly drillLoading = signal(false);

  readonly integer = integer;
  readonly money = money;
  readonly dateTime = dateTime;

  readonly dimensionLabel = computed(() => {
    switch (this.dimension()) {
      case 'team':
        return 'Team';
      case 'app':
        return 'App';
      case 'feature':
        return 'Feature';
      default:
        return 'Model';
    }
  });

  readonly totalCost = computed(() => this.rows().reduce((sum, row) => sum + row.costUsd, 0));
  readonly totalRequests = computed(() => this.rows().reduce((sum, row) => sum + row.requests, 0));
  readonly totalPrompt = computed(() => this.rows().reduce((sum, row) => sum + row.promptTokens, 0));
  readonly totalCompletion = computed(() =>
    this.rows().reduce((sum, row) => sum + row.completionTokens, 0),
  );

  readonly chart = computed<ChartData<'bar'>>(() => {
    this.theme.theme();
    const palette = chartPalette();
    const top = this.rows().slice(0, 10);
    return {
      labels: top.map((row) => row.key),
      datasets: [
        {
          label: 'Cost (USD)',
          data: top.map((row) => row.costUsd),
          backgroundColor: top.map((_, index) => palette.series[index % palette.series.length]),
          borderRadius: 6,
          borderSkipped: false,
          maxBarThickness: 28,
        },
      ],
    };
  });

  readonly options = computed(() => {
    this.theme.theme();
    return { ...baseChartOptions('bar'), indexAxis: 'y' as const };
  });

  constructor() {
    this.load();
  }

  changePreset(preset: RangePreset): void {
    this.preset.set(preset);
    this.closeDrill();
    this.load();
  }

  changeDimension(value: Dimension): void {
    this.dimension.set(value);
    this.closeDrill();
    this.load();
  }

  load(): void {
    const range = rangeForPreset(this.preset());
    this.loading.set(true);
    this.error.set(null);
    this.api.breakdown(range, this.dimension()).subscribe({
      next: (rows) => {
        this.rows.set(rows);
        this.loading.set(false);
      },
      error: (error) => {
        this.error.set(describeError(error));
        this.loading.set(false);
      },
    });
  }

  drill(row: UsageBreakdownRow): void {
    this.selected.set(row);
    this.drillLoading.set(true);
    this.drillRecords.set([]);

    const range = rangeForPreset(this.preset());
    const filter: RequestFilter = {
      from: range.from.toISOString(),
      to: range.to.toISOString(),
    };

    const dimension = this.dimension();
    if (dimension === 'app') {
      filter.app = row.key;
    } else if (dimension === 'feature') {
      filter.feature = row.key;
    } else if (dimension === 'model') {
      filter.model = row.key;
    }

    this.api.requests(filter, null, 100).subscribe({
      next: (page) => {
        const records =
          dimension === 'team'
            ? page.data.filter((record) => record.teamId === row.key)
            : page.data;
        this.drillRecords.set(records.slice(0, 25));
        this.drillLoading.set(false);
      },
      error: () => {
        this.drillLoading.set(false);
      },
    });
  }

  closeDrill(): void {
    this.selected.set(null);
    this.drillRecords.set([]);
  }

  share(row: UsageBreakdownRow): string {
    const total = this.totalCost();
    return total > 0 ? percentPoints((row.costUsd / total) * 100) : '0.0%';
  }

  cacheClass(status: string): string {
    return cacheStatusClass(status);
  }
}
