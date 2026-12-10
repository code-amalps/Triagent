import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { ApiService, RequestFilter } from '../../core/api.service';
import { RequestDetail, RequestRecord } from '../../core/api.models';
import { saveDownload } from '../../core/download';
import {
  cacheStatusClass,
  dateTime,
  describeError,
  duration,
  integer,
  money,
  percentPoints,
  rangeForPreset,
  RangePreset,
} from '../../core/format';
import { Icon } from '../../shared/icon';
import { RangePicker } from '../../shared/range-picker';

@Component({
  selector: 'app-requests',
  imports: [Icon, RangePicker],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="page">
      <div class="page-header">
        <div>
          <h1>Requests explorer</h1>
          <p>Filter metered gateway calls and inspect routing, cache, token and cost metadata.</p>
        </div>
        <div class="toolbar">
          <app-range-picker [preset]="preset()" (presetChange)="changePreset($event)" />
          <button type="button" class="btn btn-sm" (click)="reset()" [disabled]="loading()">
            <app-icon name="refresh" />
            Refresh
          </button>
          <button
            type="button"
            class="btn btn-sm"
            title="Download the filtered rows as CSV, including redacted payloads"
            (click)="exportRequests('csv')"
            [disabled]="exporting()"
          >
            <app-icon name="download" />
            CSV
          </button>
          <button
            type="button"
            class="btn btn-sm"
            title="Download the filtered rows as JSON, including redacted payloads"
            (click)="exportRequests('json')"
            [disabled]="exporting()"
          >
            <app-icon name="download" />
            JSON
          </button>
        </div>
      </div>

      <section class="card" aria-label="Request filters">
        <div class="card-body">
          <div class="field-row">
            <div class="field">
              <label for="f-app">App</label>
              <input id="f-app" class="input" placeholder="Any app" [value]="app()" (change)="setApp($event)" />
            </div>
            <div class="field">
              <label for="f-feature">Feature</label>
              <input
                id="f-feature"
                class="input"
                placeholder="Any feature"
                [value]="feature()"
                (change)="setFeature($event)"
              />
            </div>
            <div class="field">
              <label for="f-model">Served model</label>
              <input
                id="f-model"
                class="input"
                placeholder="Any model"
                [value]="model()"
                (change)="setModel($event)"
              />
            </div>
            <div class="field">
              <label for="f-status">HTTP status</label>
              <select id="f-status" class="select" [value]="status()" (change)="setStatus($event)">
                <option value="">Any</option>
                <option value="200">200 OK</option>
                <option value="400">400</option>
                <option value="401">401</option>
                <option value="429">429</option>
                <option value="500">500</option>
                <option value="502">502</option>
                <option value="503">503</option>
              </select>
            </div>
            <div class="field">
              <label for="f-cache">Cache</label>
              <select id="f-cache" class="select" [value]="cacheStatus()" (change)="setCache($event)">
                <option value="">Any</option>
                <option value="MISS">MISS</option>
                <option value="HIT-EXACT">HIT-EXACT</option>
                <option value="HIT-SEMANTIC">HIT-SEMANTIC</option>
                <option value="BYPASS">BYPASS</option>
              </select>
            </div>
            <div class="field">
              <label for="f-streamed">Streaming</label>
              <select id="f-streamed" class="select" [value]="streamed()" (change)="setStreamed($event)">
                <option value="all">Any</option>
                <option value="true">Streamed</option>
                <option value="false">Buffered</option>
              </select>
            </div>
          </div>
        </div>
      </section>

      @if (error()) {
        <div class="error-state" role="alert">
          <p>{{ error() }}</p>
          <button type="button" class="btn btn-sm" (click)="reset()">Retry</button>
        </div>
      }

      <section class="card" aria-labelledby="requests-table-heading">
        <div class="card-header">
          <h2 id="requests-table-heading">Recent requests</h2>
          <span class="badge badge-neutral">{{ integer(records().length) }} loaded</span>
        </div>
        @if (loading() && records().length === 0) {
          <div class="loading">Loading requests…</div>
        } @else if (records().length === 0) {
          <div class="empty">No requests match these filters.</div>
        } @else {
          <div class="table-wrap">
            <table class="table">
              <thead>
                <tr>
                  <th scope="col">Time</th>
                  <th scope="col">App</th>
                  <th scope="col">Feature</th>
                  <th scope="col">Requested</th>
                  <th scope="col">Served</th>
                  <th scope="col">Reason</th>
                  <th scope="col">Cache</th>
                  <th scope="col" class="num">Tokens</th>
                  <th scope="col" class="num">Cost</th>
                  <th scope="col" class="num">Latency</th>
                  <th scope="col" class="num">Status</th>
                </tr>
              </thead>
              <tbody>
                @for (record of records(); track record.id) {
                  <tr class="clickable" (click)="open(record)" tabindex="0" (keydown.enter)="open(record)">
                    <td>{{ dateTime(record.createdAt) }}</td>
                    <td>{{ record.app ?? '—' }}</td>
                    <td>{{ record.feature ?? '—' }}</td>
                    <td class="mono">{{ record.requestedModel }}</td>
                    <td class="mono">{{ record.servedDeployment ?? '—' }}</td>
                    <td>{{ record.routeReason ?? '—' }}</td>
                    <td><span class="badge" [class]="cacheClass(record.cacheStatus)">{{ record.cacheStatus }}</span></td>
                    <td class="num">{{ integer(record.promptTokens + record.completionTokens) }}</td>
                    <td class="num">{{ money(record.costUsd) }}</td>
                    <td class="num">{{ duration(record.latencyMs) }}</td>
                    <td class="num"><span class="badge" [class]="statusClass(record.statusCode)">{{ record.statusCode }}</span></td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
          <div class="card-body row">
            <span class="small muted">{{ pageHint() }}</span>
            <span class="spacer"></span>
            @if (nextCursor()) {
              <button type="button" class="btn btn-sm" (click)="loadMore()" [disabled]="loadingMore()">
                {{ loadingMore() ? 'Loading…' : 'Load more' }}
              </button>
            }
          </div>
        }
      </section>
    </div>

    @if (selected()) {
      <div class="drawer-backdrop" (click)="close()"></div>
      <aside class="drawer" role="dialog" aria-modal="true" aria-labelledby="request-title">
        <div class="drawer-header">
          <div>
            <span class="overline">Request</span>
            <h2 id="request-title" class="mono">{{ selected()!.id }}</h2>
          </div>
          <button type="button" class="btn btn-ghost btn-sm" (click)="close()" aria-label="Close">
            <app-icon name="close" />
          </button>
        </div>
        <div class="drawer-body">
          @if (detailLoading()) {
            <div class="loading">Loading request…</div>
          } @else if (detail(); as record) {
            <section class="stack">
              <h3>Identity</h3>
              <dl class="dl">
                <dt>Created</dt>
                <dd>{{ dateTime(record.createdAt) }}</dd>
                <dt>Tenant</dt>
                <dd class="mono">{{ record.tenantId }}</dd>
                <dt>Team</dt>
                <dd class="mono">{{ record.teamId ?? '—' }}</dd>
                <dt>Key</dt>
                <dd class="mono">{{ record.keyId }}</dd>
                <dt>App</dt>
                <dd>{{ record.app ?? '—' }}</dd>
                <dt>Feature</dt>
                <dd>{{ record.feature ?? '—' }}</dd>
                <dt>User hash</dt>
                <dd class="mono">{{ record.userHash ?? '—' }}</dd>
                <dt>Tags</dt>
                <dd>{{ record.tags ?? '—' }}</dd>
              </dl>
            </section>

            <section class="stack">
              <h3>Routing</h3>
              <dl class="dl">
                <dt>Requested model</dt>
                <dd class="mono">{{ record.requestedModel }}</dd>
                <dt>Served deployment</dt>
                <dd class="mono">{{ record.servedDeployment ?? '—' }}</dd>
                <dt>Route reason</dt>
                <dd>{{ record.routeReason ?? '—' }}</dd>
                <dt>Fallback from</dt>
                <dd class="mono">{{ record.fallbackFrom ?? '—' }}</dd>
                <dt>Experiment</dt>
                <dd>{{ record.experimentId ?? '—' }}{{ record.variant ? ' · ' + record.variant : '' }}</dd>
              </dl>
            </section>

            <section class="stack">
              <h3>Usage</h3>
              <dl class="dl">
                <dt>Cache</dt>
                <dd><span class="badge" [class]="cacheClass(record.cacheStatus)">{{ record.cacheStatus }}</span></dd>
                <dt>Similarity</dt>
                <dd>{{ record.similarity === null ? '—' : percentPoints(record.similarity * 100) }}</dd>
                <dt>Prompt tokens</dt>
                <dd>{{ integer(record.promptTokens) }}{{ record.tokensEstimated ? ' (estimated)' : '' }}</dd>
                <dt>Completion tokens</dt>
                <dd>{{ integer(record.completionTokens) }}</dd>
                <dt>Cached prompt tokens</dt>
                <dd>{{ integer(record.cachedPromptTokens) }}</dd>
                <dt>Tokens saved</dt>
                <dd>{{ integer(record.tokensSaved) }}</dd>
                <dt>Cost</dt>
                <dd>{{ money(record.costUsd) }}</dd>
                <dt>Cost avoided</dt>
                <dd>{{ money(record.costAvoidedUsd) }}</dd>
                <dt>Latency</dt>
                <dd>{{ duration(record.latencyMs) }}</dd>
                <dt>TTFB</dt>
                <dd>{{ duration(record.ttfbMs) }}</dd>
                <dt>Streamed</dt>
                <dd>{{ record.streamed ? 'Yes' : 'No' }}</dd>
                <dt>Finish reason</dt>
                <dd>{{ record.finishReason ?? '—' }}</dd>
                <dt>Status</dt>
                <dd><span class="badge" [class]="statusClass(record.statusCode)">{{ record.statusCode }}</span></dd>
                <dt>Error code</dt>
                <dd>{{ record.errorCode ?? '—' }}</dd>
              </dl>
            </section>

            <section class="stack">
              <h3>Evaluation</h3>
              @if (record.evaluations.length === 0) {
                <p class="small muted">No judge result yet. The evaluation worker samples logged requests automatically.</p>
              } @else {
                @for (evaluation of record.evaluations; track evaluation.id) {
                  <div class="inset-panel card-pad">
                    <div class="row">
                      <span class="badge badge-info">{{ evaluation.rubricVersion }}</span>
                      <span class="small muted">{{ evaluation.judgeModel }}</span>
                      <span class="spacer"></span>
                      <span class="small muted">{{ dateTime(evaluation.createdAt) }}</span>
                    </div>
                    @if (evaluation.judgeError) {
                      <p class="small" style="color: var(--danger-600)">Judge error: {{ evaluation.judgeError }}</p>
                    } @else {
                      <dl class="dl">
                        <dt>Correctness</dt>
                        <dd>{{ score(evaluation.correctness) }}</dd>
                        <dt>Helpfulness</dt>
                        <dd>{{ score(evaluation.helpfulness) }}</dd>
                        <dt>Groundedness</dt>
                        <dd>{{ score(evaluation.groundedness) }}</dd>
                        <dt>Reasoning</dt>
                        <dd>{{ evaluation.reasoning ?? '—' }}</dd>
                      </dl>
                    }
                  </div>
                }
              }
            </section>

            <section class="stack">
              <h3>Feedback</h3>
              @if (record.feedback.length === 0) {
                <p class="small muted">No user feedback for this request.</p>
              } @else {
                @for (item of record.feedback; track item.id) {
                  <div class="inset-panel card-pad">
                    <div class="row">
                      <span class="badge" [class]="item.rating === 'up' ? 'badge-success' : 'badge-danger'">
                        {{ item.rating === 'up' ? 'Thumbs up' : 'Thumbs down' }}
                      </span>
                      <span class="spacer"></span>
                      <span class="small muted">{{ dateTime(item.createdAt) }}</span>
                    </div>
                    @if (item.comment) {
                      <p class="small">{{ item.comment }}</p>
                    }
                  </div>
                }
              }
            </section>

            <section class="inset-panel card-pad">
              <h3>Prompt &amp; response payload</h3>
              @if (record.payload; as payload) {
                <p class="small muted">
                  Redacted copy · {{ integer(payload.redactionCount) }} redaction(s) · retained until
                  {{ dateTime(payload.expiresAt) }}
                </p>
                <h4>Prompt</h4>
                <pre class="payload">{{ payload.promptRedacted }}</pre>
                <h4>Response</h4>
                <pre class="payload">{{ payload.responseRedacted ?? '(no response was captured)' }}</pre>
              } @else {
                <p class="small muted">
                  No payload was retained. Capture requires logging to be enabled on the key and the
                  global sampler to select the request.
                </p>
              }
            </section>
          }
        </div>
        <div class="drawer-footer">
          <button type="button" class="btn btn-sm" (click)="close()">Close</button>
        </div>
      </aside>
    }
  `,
  styles: [
    `
      tr.clickable {
        cursor: pointer;
      }
      tr.clickable:focus-visible {
        outline: 2px solid var(--accent-500);
        outline-offset: -2px;
      }
      pre.payload {
        margin: var(--space-2) 0 var(--space-4);
        padding: var(--space-3);
        border-radius: var(--radius-md);
        background: var(--bg-subtle);
        font-size: var(--text-xs);
        white-space: pre-wrap;
        word-break: break-word;
        max-height: 18rem;
        overflow: auto;
      }
    `,
  ],
})
export class RequestsPage {
  private readonly api = inject(ApiService);

  readonly preset = signal<RangePreset>('24h');
  readonly app = signal('');
  readonly feature = signal('');
  readonly model = signal('');
  readonly status = signal('');
  readonly cacheStatus = signal('');
  readonly streamed = signal('all');

  readonly records = signal<RequestRecord[]>([]);
  readonly nextCursor = signal<string | null>(null);
  readonly loading = signal(false);
  readonly loadingMore = signal(false);
  readonly exporting = signal(false);
  readonly error = signal<string | null>(null);

  readonly selected = signal<RequestRecord | null>(null);
  readonly detail = signal<RequestDetail | null>(null);
  readonly detailLoading = signal(false);

  readonly integer = integer;
  readonly money = money;
  readonly dateTime = dateTime;
  readonly duration = duration;
  readonly percentPoints = percentPoints;

  readonly pageHint = computed(() => {
    const count = this.records().length;
    return count === 0 ? 'No rows' : `Showing ${count} request${count === 1 ? '' : 's'}`;
  });

  constructor() {
    this.reset();
  }

  changePreset(preset: RangePreset): void {
    this.preset.set(preset);
    this.reset();
  }

  setApp(event: Event): void {
    this.app.set(this.value(event));
    this.reset();
  }

  setFeature(event: Event): void {
    this.feature.set(this.value(event));
    this.reset();
  }

  setModel(event: Event): void {
    this.model.set(this.value(event));
    this.reset();
  }

  setStatus(event: Event): void {
    this.status.set(this.value(event));
    this.reset();
  }

  setCache(event: Event): void {
    this.cacheStatus.set(this.value(event));
    this.reset();
  }

  setStreamed(event: Event): void {
    this.streamed.set(this.value(event));
    this.reset();
  }

  reset(): void {
    this.loading.set(true);
    this.error.set(null);
    this.api.requests(this.filter(), null, 50).subscribe({
      next: (page) => {
        this.records.set(page.data);
        this.nextCursor.set(page.nextCursor);
        this.loading.set(false);
      },
      error: (error) => {
        this.error.set(describeError(error));
        this.loading.set(false);
      },
    });
  }

  loadMore(): void {
    const cursor = this.nextCursor();
    if (!cursor) {
      return;
    }

    this.loadingMore.set(true);
    this.api.requests(this.filter(), cursor, 50).subscribe({
      next: (page) => {
        this.records.update((rows) => [...rows, ...page.data]);
        this.nextCursor.set(page.nextCursor);
        this.loadingMore.set(false);
      },
      error: (error) => {
        this.error.set(describeError(error));
        this.loadingMore.set(false);
      },
    });
  }

  exportRequests(format: 'csv' | 'json'): void {
    this.exporting.set(true);
    this.error.set(null);
    this.api.exportRequests(this.filter(), format).subscribe({
      next: (response) => {
        saveDownload(response, `tokengate-requests.${format}`);
        this.exporting.set(false);
      },
      error: (error) => {
        this.error.set(describeError(error));
        this.exporting.set(false);
      },
    });
  }

  open(record: RequestRecord): void {
    this.selected.set(record);
    this.detail.set(null);
    this.detailLoading.set(true);
    this.api.request(record.id).subscribe({
      next: (full) => {
        this.detail.set(full);
        this.detailLoading.set(false);
      },
      error: () => {
        this.detailLoading.set(false);
      },
    });
  }

  close(): void {
    this.selected.set(null);
    this.detail.set(null);
  }

  statusClass(status: number): string {
    if (status >= 500) {
      return 'badge-danger';
    }
    if (status >= 400) {
      return 'badge-warning';
    }
    return 'badge-success';
  }

  cacheClass(status: string): string {
    return cacheStatusClass(status);
  }

  score(value: number | null): string {
    return value === null ? '—' : `${value} / 5`;
  }

  private filter(): RequestFilter {
    const range = rangeForPreset(this.preset());
    return {
      from: range.from.toISOString(),
      to: range.to.toISOString(),
      app: this.app() || null,
      feature: this.feature() || null,
      model: this.model() || null,
      status: this.status() ? Number(this.status()) : null,
      cacheStatus: this.cacheStatus() || null,
      streamed:
        this.streamed() === 'all' ? null : this.streamed() === 'true' ? true : false,
    };
  }

  private value(event: Event): string {
    return (event.target as HTMLInputElement | HTMLSelectElement).value;
  }
}
