import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ApiService } from '../../core/api.service';
import { AuditRow } from '../../core/api.models';
import { dateTime, describeError } from '../../core/format';
import { Icon } from '../../shared/icon';

const ACTION_GROUPS = [
  { value: '', label: 'All actions' },
  { value: 'key.', label: 'Key changes' },
  { value: 'tenant.', label: 'Tenant changes' },
  { value: 'team.', label: 'Team changes' },
  { value: 'budget.', label: 'Budget changes' },
  { value: 'pricing.', label: 'Pricing changes' },
  { value: 'routing.', label: 'Routing changes' },
  { value: 'cache.', label: 'Cache actions' },
  { value: 'setup.', label: 'Setup' },
  { value: 'seed.', label: 'Demo seed' },
];

@Component({
  selector: 'app-audit',
  imports: [FormsModule, Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="page">
      <div class="page-header">
        <div>
          <h1>Audit log</h1>
          <p>Every admin mutation is recorded with the acting key, role and tenant.</p>
        </div>
        <div class="toolbar">
          <button type="button" class="btn btn-sm" (click)="load()" [disabled]="loading()">
            <app-icon name="refresh" />
            Refresh
          </button>
        </div>
      </div>

      <section class="card" aria-labelledby="audit-filter-heading">
        <div class="card-header">
          <h2 id="audit-filter-heading">Filters</h2>
          <span class="badge badge-neutral">{{ rows().length }} rows</span>
        </div>
        <div class="card-body">
          <div class="field-row">
            <div class="field">
              <label for="audit-action">Action</label>
              <select
                id="audit-action"
                class="select"
                [ngModel]="action()"
                (ngModelChange)="action.set($event)"
              >
                @for (group of actionGroups; track group.value) {
                  <option [value]="group.value">{{ group.label }}</option>
                }
              </select>
            </div>
            <div class="field">
              <label for="audit-actor">Actor key prefix or id</label>
              <input
                id="audit-actor"
                class="input mono"
                placeholder="tg_admin_ab"
                [ngModel]="actor()"
                (ngModelChange)="actor.set($event)"
              />
            </div>
            <div class="field">
              <label for="audit-target">Target id</label>
              <input
                id="audit-target"
                class="input mono"
                placeholder="01J…"
                [ngModel]="targetId()"
                (ngModelChange)="targetId.set($event)"
              />
            </div>
            <div class="field">
              <label>&nbsp;</label>
              <button type="button" class="btn btn-primary" (click)="load()" [disabled]="loading()">
                Apply filters
              </button>
            </div>
          </div>
        </div>
      </section>

      @if (error()) {
        <div class="error-state" role="alert">
          <p>{{ error() }}</p>
          <button type="button" class="btn btn-sm" (click)="load()">Retry</button>
        </div>
      }

      <section class="card" aria-labelledby="audit-table-heading">
        <div class="card-header">
          <h2 id="audit-table-heading">Entries</h2>
          <span class="small tertiary">Newest first · max {{ limit }}</span>
        </div>
        @if (loading() && rows().length === 0) {
          <div class="empty">Loading audit entries…</div>
        } @else if (rows().length === 0) {
          <div class="empty">No audit entries match these filters.</div>
        } @else {
          <div class="table-wrap">
            <table class="table">
              <thead>
                <tr>
                  <th scope="col">Time</th>
                  <th scope="col">Actor</th>
                  <th scope="col">Action</th>
                  <th scope="col">Target</th>
                  <th scope="col">Detail</th>
                </tr>
              </thead>
              <tbody>
                @for (row of rows(); track row.id) {
                  <tr>
                    <td class="nowrap">{{ dateTime(row.createdAt) }}</td>
                    <td>
                      <span class="cell-stack">
                        <span class="mono">{{ row.actorPrefix || row.actorKeyId }}</span>
                        <span class="small tertiary">{{ row.actorRole }}</span>
                      </span>
                    </td>
                    <td>
                      <span class="badge" [class]="badgeClass(row.action)">{{ row.action }}</span>
                    </td>
                    <td>
                      <span class="cell-stack">
                        <span>{{ row.targetType }}</span>
                        @if (row.targetId) {
                          <span class="small mono tertiary">{{ row.targetId }}</span>
                        }
                      </span>
                    </td>
                    <td>
                      @if (row.detail) {
                        <details>
                          <summary class="small">Inspect</summary>
                          <pre class="detail">{{ pretty(row.detail) }}</pre>
                        </details>
                      } @else {
                        <span class="tertiary">—</span>
                      }
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        }
      </section>
    </div>
  `,
  styles: [
    `
      .nowrap {
        white-space: nowrap;
      }
      .cell-stack {
        display: flex;
        flex-direction: column;
        gap: 0.1rem;
      }
      .detail {
        margin: var(--space-2) 0 0;
        max-width: 32rem;
        padding: var(--space-2);
        border-radius: var(--radius-sm);
        background: var(--bg-inset);
        font-family: var(--font-mono);
        font-size: 0.72rem;
        white-space: pre-wrap;
        word-break: break-word;
      }
      summary {
        cursor: pointer;
        color: var(--accent-600);
      }
    `,
  ],
})
export class AuditPage {
  private readonly api = inject(ApiService);

  readonly actionGroups = ACTION_GROUPS;
  readonly limit = 200;

  readonly rows = signal<AuditRow[]>([]);
  readonly action = signal('');
  readonly actor = signal('');
  readonly targetId = signal('');
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);

  readonly dateTime = dateTime;

  constructor() {
    this.load();
  }

  load(): void {
    this.loading.set(true);
    this.error.set(null);
    this.api
      .audit({
        limit: this.limit,
        action: this.action() || null,
        actor: this.actor().trim() || null,
        targetId: this.targetId().trim() || null,
      })
      .subscribe({
        next: (page) => {
          this.rows.set(page.data);
          this.loading.set(false);
        },
        error: (error) => {
          this.error.set(describeError(error));
          this.loading.set(false);
        },
      });
  }

  badgeClass(action: string): string {
    if (action.startsWith('tenant.') || action.startsWith('team.')) {
      return 'badge-neutral';
    }
    if (action.endsWith('.delete') || action.endsWith('.revoke')) {
      return 'badge-danger';
    }
    return 'badge-success';
  }

  pretty(detail: string): string {
    try {
      return JSON.stringify(JSON.parse(detail), null, 2);
    } catch {
      return detail;
    }
  }
}
