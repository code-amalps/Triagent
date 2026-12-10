import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import type { ChartData } from 'chart.js';
import { forkJoin } from 'rxjs';
import { ApiService } from '../../core/api.service';
import {
  EvalCompareResult,
  EvalRunRow,
  WorstExample,
} from '../../core/api.models';
import { baseChartOptions, chartPalette } from '../../core/charting';
import {
  dateTime,
  describeError,
  duration,
  integer,
  money,
  percent,
  rangeForPreset,
  RangePreset,
} from '../../core/format';
import { SessionService } from '../../core/session.service';
import { ThemeService } from '../../core/theme.service';
import { Chart } from '../../shared/chart';
import { Icon } from '../../shared/icon';
import { RangePicker } from '../../shared/range-picker';

@Component({
  selector: 'app-evaluations',
  imports: [Chart, Icon, RangePicker],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="page">
      <div class="page-header">
        <div>
          <h1>Evaluations</h1>
          <p>Compare prompt variants with judge scores, confidence intervals and user feedback.</p>
        </div>
        <div class="toolbar">
          <app-range-picker [preset]="preset()" (presetChange)="changePreset($event)" />
          <label class="field-inline">
            <span>Experiment</span>
            <input
              class="input input-compact"
              [value]="experiment()"
              (change)="setExperiment($event)"
              placeholder="Any"
            />
          </label>
          <button type="button" class="btn btn-sm" (click)="load()" [disabled]="loading()">
            <app-icon name="refresh" />
            Refresh
          </button>
          @if (session.canMutate()) {
            <button type="button" class="btn btn-sm" (click)="seed()" [disabled]="seeding()">
              {{ seeding() ? 'Seeding…' : 'Seed demo A/B data' }}
            </button>
            <button type="button" class="btn btn-sm btn-primary" (click)="queueRun()" [disabled]="queueing()">
              {{ queueing() ? 'Queueing…' : 'Queue judge run' }}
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

      @if (message()) {
        <div class="banner banner-info" role="status">
          <span>{{ message() }}</span>
          <button type="button" class="btn btn-ghost btn-sm" (click)="message.set(null)">Dismiss</button>
        </div>
      }

      @if (loading() && variants().length === 0) {
        <div class="loading">Loading evaluations…</div>
      } @else if (variants().length === 0) {
        <section class="card">
          <div class="empty">
            <p>No evaluation data in this window.</p>
            @if (session.canMutate()) {
              <p class="small muted">
                Seed deterministic A/B demo traffic to see the comparison, or let gateway traffic and the
                judge worker create data.
              </p>
            }
          </div>
        </section>
      } @else {
        <section class="grid" aria-label="Evaluation summary">
          <article class="card stat">
            <span class="stat-label">Variants</span>
            <span class="stat-value">{{ variants().length }}</span>
            <span class="stat-helper">{{ integer(totalJudged()) }} judged responses</span>
          </article>
          <article class="card stat">
            <span class="stat-label">Best mean score</span>
            <span class="stat-value">{{ best()?.variant ?? '—' }}</span>
            <span class="stat-helper">
              {{ score(best()?.meanScore) }} · CI {{ score(best()?.ciLower) }}–{{ score(best()?.ciUpper) }}
            </span>
          </article>
          <article class="card stat">
            <span class="stat-label">Thumbs up</span>
            <span class="stat-value">{{ percent(thumbsRatio()) }}</span>
            <span class="stat-helper">{{ integer(thumbsUp()) }} up · {{ integer(thumbsDown()) }} down</span>
          </article>
          <article class="card stat">
            <span class="stat-label">Judge errors</span>
            <span class="stat-value">{{ integer(judgeErrors()) }}</span>
            <span class="stat-helper">Strict JSON, one retry</span>
          </article>
        </section>

        <section class="card" aria-labelledby="compare-heading">
          <div class="card-header">
            <h2 id="compare-heading">Variant comparison</h2>
            <span class="badge badge-neutral">95% bootstrap CI</span>
          </div>
          <div class="table-wrap">
            <table class="table">
              <thead>
                <tr>
                  <th scope="col">Variant</th>
                  <th scope="col" class="num">Requests</th>
                  <th scope="col" class="num">Judged</th>
                  <th scope="col" class="num">Mean</th>
                  <th scope="col" class="num">Std dev</th>
                  <th scope="col" class="num">95% CI</th>
                  <th scope="col" class="num">Correct</th>
                  <th scope="col" class="num">Helpful</th>
                  <th scope="col" class="num">Grounded</th>
                  <th scope="col" class="num">Thumbs</th>
                  <th scope="col" class="num">Cost / 1k</th>
                  <th scope="col" class="num">p50</th>
                  <th scope="col" class="num">p95</th>
                </tr>
              </thead>
              <tbody>
                @for (variant of variants(); track variant.variant) {
                  <tr>
                    <td class="mono">{{ variant.variant }}</td>
                    <td class="num">{{ integer(variant.requests) }}</td>
                    <td class="num">{{ integer(variant.judged) }}</td>
                    <td class="num"><strong>{{ score(variant.meanScore) }}</strong></td>
                    <td class="num">{{ score(variant.standardDeviation) }}</td>
                    <td class="num">
                      {{ score(variant.ciLower) }}–{{ score(variant.ciUpper) }}
                    </td>
                    <td class="num">{{ score(variant.correctness) }}</td>
                    <td class="num">{{ score(variant.helpfulness) }}</td>
                    <td class="num">{{ score(variant.groundedness) }}</td>
                    <td class="num">
                      {{ integer(variant.thumbsUp) }} / {{ integer(variant.thumbsDown) }}
                    </td>
                    <td class="num">{{ money(variant.costPer1kUsd) }}</td>
                    <td class="num">{{ duration(variant.p50LatencyMs) }}</td>
                    <td class="num">{{ duration(variant.p95LatencyMs) }}</td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
          <div class="card-body">
            <p class="small muted">
              Mean is the average of correctness and helpfulness (1–5). Intervals resample the judged
              scores {{ confidenceResamples }} times with a fixed seed, so repeated loads are stable.
            </p>
          </div>
        </section>

        <div class="split">
          <section class="card split-main" aria-labelledby="distribution-heading">
            <div class="card-header">
              <h2 id="distribution-heading">Score distribution</h2>
            </div>
            <div class="card-body">
              <app-chart type="bar" [data]="distributionChart()" [options]="barOptions()" [square]="true" />
            </div>
          </section>

          <section class="card split-side" aria-labelledby="worst-heading">
            <div class="card-header">
              <h2 id="worst-heading">Worst examples</h2>
            </div>
            @if (worst().length === 0) {
              <div class="empty">No judged examples yet.</div>
            } @else {
              <ul class="example-list">
                @for (example of worst(); track example.requestId) {
                  <li>
                    <div class="row">
                      <span class="badge badge-warning">score {{ example.score.toFixed(1) }}</span>
                      <span class="mono small">{{ example.variant }}</span>
                      <span class="spacer"></span>
                      <span class="mono small muted">{{ example.requestId }}</span>
                    </div>
                    <p class="small">{{ example.promptExcerpt }}</p>
                    @if (example.reasoning) {
                      <p class="small muted">{{ example.reasoning }}</p>
                    }
                  </li>
                }
              </ul>
            }
          </section>
        </div>

        <section class="card" aria-labelledby="runs-heading">
          <div class="card-header">
            <h2 id="runs-heading">Recent judge runs</h2>
            <span class="badge badge-neutral">{{ runs().length }}</span>
          </div>
          @if (runs().length === 0) {
            <div class="empty">No judge runs recorded.</div>
          } @else {
            <div class="table-wrap">
              <table class="table">
                <thead>
                  <tr>
                    <th scope="col">Created</th>
                    <th scope="col">Window</th>
                    <th scope="col">Experiment</th>
                    <th scope="col">Judge</th>
                    <th scope="col">Status</th>
                    <th scope="col" class="num">Sampled</th>
                    <th scope="col" class="num">Evaluated</th>
                    <th scope="col" class="num">Errors</th>
                  </tr>
                </thead>
                <tbody>
                  @for (run of runs(); track run.id) {
                    <tr>
                      <td>{{ dateTime(run.createdAt) }}</td>
                      <td class="small">
                        {{ dateTime(run.from) }} – {{ dateTime(run.to) }}
                      </td>
                      <td>{{ run.experimentId ?? '—' }}</td>
                      <td class="mono">{{ run.judgeModel }}</td>
                      <td>
                        <span class="badge" [class]="statusClass(run.status)">{{ run.status }}</span>
                      </td>
                      <td class="num">{{ integer(run.sampled) }}</td>
                      <td class="num">{{ integer(run.evaluated) }}</td>
                      <td class="num">{{ integer(run.errors) }}</td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          }
        </section>
      }
    </div>
  `,
  styles: [
    `
      .field-inline {
        display: inline-flex;
        align-items: center;
        gap: var(--space-2);
        font-size: var(--text-xs);
        color: var(--text-secondary);
      }
      .input-compact {
        width: 9rem;
      }
      .example-list {
        list-style: none;
        margin: 0;
        padding: var(--space-3);
        display: flex;
        flex-direction: column;
        gap: var(--space-2);
      }
      .example-list li {
        padding: var(--space-3);
        border-radius: var(--radius-md);
        background: var(--bg-subtle);
      }
      .example-list p {
        margin: var(--space-2) 0 0;
      }
    `,
  ],
})
export class EvaluationsPage {
  private readonly api = inject(ApiService);
  private readonly theme = inject(ThemeService);
  readonly session = inject(SessionService);

  readonly confidenceResamples = 1000;
  readonly preset = signal<RangePreset>('7d');
  readonly experiment = signal('homepage');
  readonly loading = signal(false);
  readonly seeding = signal(false);
  readonly queueing = signal(false);
  readonly error = signal<string | null>(null);
  readonly message = signal<string | null>(null);
  readonly result = signal<EvalCompareResult | null>(null);
  readonly runs = signal<EvalRunRow[]>([]);

  readonly integer = integer;
  readonly money = money;
  readonly percent = percent;
  readonly dateTime = dateTime;
  readonly duration = duration;

  readonly variants = computed(() => this.result()?.variants ?? []);
  readonly totalJudged = computed(() => this.variants().reduce((sum, item) => sum + item.judged, 0));
  readonly judgeErrors = computed(() => this.variants().reduce((sum, item) => sum + item.judgeErrors, 0));
  readonly thumbsUp = computed(() => this.variants().reduce((sum, item) => sum + item.thumbsUp, 0));
  readonly thumbsDown = computed(() => this.variants().reduce((sum, item) => sum + item.thumbsDown, 0));
  readonly thumbsRatio = computed(() => {
    const total = this.thumbsUp() + this.thumbsDown();
    return total === 0 ? null : this.thumbsUp() / total;
  });
  readonly best = computed(() => {
    const scored = this.variants().filter((item) => item.meanScore !== null);
    return scored.sort((a, b) => (b.meanScore ?? 0) - (a.meanScore ?? 0))[0] ?? null;
  });

  readonly worst = computed(() => {
    const all: WorstExample[] = [];
    for (const variant of this.variants()) {
      all.push(...variant.worstExamples);
    }
    return all.sort((a, b) => a.score - b.score).slice(0, 8);
  });

  readonly distributionChart = computed<ChartData<'bar'>>(() => {
    this.theme.theme();
    const palette = chartPalette();
    const variants = this.variants();
    return {
      labels: ['1', '2', '3', '4', '5'],
      datasets: variants.map((variant, index) => ({
        label: variant.variant,
        data: variant.scoreDistribution,
        backgroundColor: palette.series[index % palette.series.length],
        borderRadius: 4,
        maxBarThickness: 28,
      })),
    };
  });

  readonly barOptions = computed(() => {
    this.theme.theme();
    return baseChartOptions('bar');
  });

  constructor() {
    this.load();
  }

  changePreset(preset: RangePreset): void {
    this.preset.set(preset);
    this.load();
  }

  setExperiment(event: Event): void {
    this.experiment.set((event.target as HTMLInputElement).value.trim());
    this.load();
  }

  load(): void {
    const range = rangeForPreset(this.preset());
    this.loading.set(true);
    this.error.set(null);

    forkJoin({
      compare: this.api.evalsCompare(range, this.experiment() || null),
      runs: this.api.evalRuns(25),
    }).subscribe({
      next: (data) => {
        this.result.set(data.compare);
        this.runs.set(data.runs.data);
        this.loading.set(false);
      },
      error: (error) => {
        this.error.set(describeError(error));
        this.loading.set(false);
      },
    });
  }

  seed(): void {
    this.seeding.set(true);
    this.api.seedEvalDemo().subscribe({
      next: (result) => {
        this.message.set(
          result.requests > 0
            ? `Seeded ${result.requests} demo requests for experiment "${result.experimentId}".`
            : 'Demo A/B data already exists for this tenant.',
        );
        this.seeding.set(false);
        this.load();
      },
      error: (error) => {
        this.message.set(describeError(error));
        this.seeding.set(false);
      },
    });
  }

  queueRun(): void {
    const range = rangeForPreset(this.preset());
    this.queueing.set(true);
    this.api
      .startEvalRun({
        from: range.from.toISOString(),
        to: range.to.toISOString(),
        experimentId: this.experiment() || null,
      })
      .subscribe({
        next: (run) => {
          this.message.set(`Queued judge run ${run.id}. Results appear after the worker finishes.`);
          this.queueing.set(false);
          this.load();
        },
        error: (error) => {
          this.message.set(describeError(error));
          this.queueing.set(false);
        },
      });
  }

  score(value: number | null | undefined): string {
    return value === null || value === undefined ? '—' : value.toFixed(2);
  }

  statusClass(status: string): string {
    switch (status) {
      case 'completed':
        return 'badge-success';
      case 'completed_with_errors':
      case 'running':
      case 'queued':
        return 'badge-warning';
      case 'failed':
        return 'badge-danger';
      default:
        return 'badge-neutral';
    }
  }
}
