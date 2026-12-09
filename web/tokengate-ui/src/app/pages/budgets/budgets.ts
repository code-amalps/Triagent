import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ApiService } from '../../core/api.service';
import { AlertRow, BudgetInput, BudgetRow } from '../../core/api.models';
import { dateTime, describeError, integer, money, percentPoints } from '../../core/format';
import { SessionService } from '../../core/session.service';
import { Icon } from '../../shared/icon';

@Component({
  selector: 'app-budgets',
  imports: [FormsModule, Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="page">
      <div class="page-header">
        <div>
          <h1>Budgets &amp; alerts</h1>
          <p>Monthly tenant, team and app limits with soft-threshold alerts and hard-limit enforcement.</p>
        </div>
        <div class="toolbar">
          <button type="button" class="btn btn-sm" (click)="load()" [disabled]="loading()">
            <app-icon name="refresh" />
            Refresh
          </button>
          @if (session.canMutate()) {
            <button type="button" class="btn btn-primary btn-sm" (click)="openCreate()">
              <app-icon name="plus" />
              New budget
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

      <section class="grid-wide" aria-label="Budgets">
        @if (budgets().length === 0 && !loading()) {
          <div class="card card-pad empty">
            No budgets yet. Create a tenant, team or app budget to start enforcing spend.
          </div>
        }
        @for (budget of budgets(); track budget.id) {
          <article class="card budget-card">
            <div class="card-header">
              <div class="stack-tight">
                <span class="overline">{{ budget.period }}</span>
                <h2>{{ budgetLabel(budget) }}</h2>
              </div>
              <span class="badge" [class]="budget.hardLimit ? 'badge-danger' : 'badge-info'">
                {{ budget.hardLimit ? 'Hard limit' : 'Soft limit' }}
              </span>
            </div>
            <div class="card-body stack">
              <div class="row">
                <span class="stat-value">{{ money(budget.spentUsd) }}</span>
                <span class="muted">of {{ money(budget.monthlyUsd) }}</span>
                <span class="spacer"></span>
                <span class="badge" [class]="progressBadge(budget)">{{ percentPoints(budget.usedPercent) }}</span>
              </div>
              <div class="progress" [class.warn]="isWarn(budget)" [class.danger]="isDanger(budget)">
                <span [style.width.%]="barWidth(budget)"></span>
              </div>
              <div class="dl">
                <dt>Remaining</dt>
                <dd>{{ money(budget.remainingUsd) }}</dd>
                <dt>Soft threshold</dt>
                <dd>{{ budget.softPercent }}%</dd>
                <dt>Scope</dt>
                <dd>{{ budgetLabel(budget) }}</dd>
                <dt>Budget id</dt>
                <dd class="mono">{{ budget.id }}</dd>
              </div>
            </div>
            <div class="card-body card-footer">
              @if (session.canMutate()) {
                <button type="button" class="btn btn-sm" (click)="openEdit(budget)">Edit</button>
              } @else {
                <span class="small tertiary">Read-only</span>
              }
            </div>
          </article>
        }
      </section>

      <section class="card" aria-labelledby="alerts-heading">
        <div class="card-header">
          <h2 id="alerts-heading">Alerts</h2>
          <span class="badge badge-neutral">{{ integer(alerts().length) }}</span>
        </div>
        @if (alerts().length === 0) {
          <div class="empty">No alerts have fired. Soft thresholds and 100% crossings appear here.</div>
        } @else {
          <div class="table-wrap">
            <table class="table">
              <thead>
                <tr>
                  <th scope="col">Fired</th>
                  <th scope="col">Period</th>
                  <th scope="col" class="num">Threshold</th>
                  <th scope="col">Budget</th>
                  <th scope="col">Message</th>
                  <th scope="col">Delivery</th>
                </tr>
              </thead>
              <tbody>
                @for (alert of alerts(); track alert.id) {
                  <tr>
                    <td>{{ dateTime(alert.createdAt) }}</td>
                    <td>{{ alert.period }}</td>
                    <td class="num">
                      <span class="badge" [class]="alert.thresholdPercent >= 100 ? 'badge-danger' : 'badge-warning'">
                        {{ alert.thresholdPercent }}%
                      </span>
                    </td>
                    <td class="mono">{{ alert.budgetId ?? '—' }}</td>
                    <td class="wrap">{{ alert.message }}</td>
                    <td>
                      <span class="badge" [class]="alert.delivered ? 'badge-success' : 'badge-neutral'">
                        {{ alert.delivered ? 'Delivered' : 'Recorded' }}
                      </span>
                      @if (alert.deliveryError) {
                        <span class="small muted"> {{ alert.deliveryError }}</span>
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

    @if (modalOpen()) {
      <div class="modal-backdrop" (click)="modalOpen.set(false)">
        <div class="modal" role="dialog" aria-modal="true" aria-labelledby="budget-dialog-title" (click)="$event.stopPropagation()">
          <div class="card-header">
            <h2 id="budget-dialog-title">{{ editing() ? 'Edit budget' : 'New budget' }}</h2>
            <button type="button" class="btn btn-ghost btn-sm" (click)="modalOpen.set(false)" aria-label="Close">
              <app-icon name="close" />
            </button>
          </div>
          <div class="card-body stack">
            @if (formError()) {
              <div class="error-state" role="alert"><p>{{ formError() }}</p></div>
            }
            <div class="field-row">
              <div class="field">
                <label for="b-monthly">Monthly limit (USD)</label>
                <input
                  id="b-monthly"
                  class="input"
                  type="number"
                  min="0"
                  step="0.01"
                  [ngModel]="formMonthly()"
                  (ngModelChange)="formMonthly.set($event)"
                />
              </div>
              <div class="field">
                <label for="b-soft">Soft threshold (%)</label>
                <input
                  id="b-soft"
                  class="input"
                  type="number"
                  min="1"
                  max="100"
                  [ngModel]="formSoft()"
                  (ngModelChange)="formSoft.set($event)"
                />
              </div>
            </div>
            <div class="field-row">
              <div class="field">
                <label for="b-team">Team (optional)</label>
                <input
                  id="b-team"
                  class="input"
                  placeholder="Any team"
                  [ngModel]="formTeam()"
                  (ngModelChange)="formTeam.set($event)"
                />
              </div>
              <div class="field">
                <label for="b-app">App (optional)</label>
                <input
                  id="b-app"
                  class="input"
                  placeholder="Any app"
                  [ngModel]="formApp()"
                  (ngModelChange)="formApp.set($event)"
                />
              </div>
            </div>
            <label class="checkbox">
              <input
                type="checkbox"
                [ngModel]="formHard()"
                (ngModelChange)="formHard.set($event)"
              />
              Hard limit — reject requests with 429 once the month is exhausted
            </label>
            <p class="small muted">
              Tenant is taken from the admin key. A team and app narrow the scope; leave both empty
              for a tenant-wide budget.
            </p>
          </div>
          <div class="drawer-footer">
            <button type="button" class="btn btn-sm" (click)="modalOpen.set(false)">Cancel</button>
            <button type="button" class="btn btn-primary btn-sm" (click)="save()" [disabled]="saving()">
              {{ saving() ? 'Saving…' : editing() ? 'Save changes' : 'Create budget' }}
            </button>
          </div>
        </div>
      </div>
    }
  `,
  styles: [
    `
      .stack-tight {
        display: flex;
        flex-direction: column;
        gap: 0.1rem;
      }
      .budget-card {
        display: flex;
        flex-direction: column;
      }
      .budget-card .card-body {
        flex: 1;
      }
      .card-footer {
        border-top: 1px solid var(--border-subtle);
        display: flex;
        justify-content: flex-end;
      }
      .wrap {
        white-space: normal;
        max-width: 26rem;
      }
    `,
  ],
})
export class BudgetsPage {
  private readonly api = inject(ApiService);
  readonly session = inject(SessionService);

  readonly budgets = signal<BudgetRow[]>([]);
  readonly alerts = signal<AlertRow[]>([]);
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);

  readonly modalOpen = signal(false);
  readonly editing = signal<BudgetRow | null>(null);
  readonly saving = signal(false);
  readonly formError = signal<string | null>(null);

  readonly formMonthly = signal(100);
  readonly formSoft = signal(80);
  readonly formTeam = signal('');
  readonly formApp = signal('');
  readonly formHard = signal(false);

  readonly integer = integer;
  readonly money = money;
  readonly dateTime = dateTime;
  readonly percentPoints = percentPoints;

  readonly totalBudget = computed(() =>
    this.budgets().reduce((sum, budget) => sum + budget.monthlyUsd, 0),
  );

  constructor() {
    this.load();
  }

  load(): void {
    this.loading.set(true);
    this.error.set(null);
    this.api.budgets().subscribe({
      next: (page) => {
        this.budgets.set(page.data);
        this.api.alerts(100).subscribe({
          next: (alerts) => this.alerts.set(alerts.data),
          error: () => this.alerts.set([]),
        });
        this.loading.set(false);
      },
      error: (error) => {
        this.error.set(describeError(error));
        this.loading.set(false);
      },
    });
  }

  openCreate(): void {
    this.editing.set(null);
    this.formMonthly.set(100);
    this.formSoft.set(80);
    this.formTeam.set('');
    this.formApp.set('');
    this.formHard.set(false);
    this.formError.set(null);
    this.modalOpen.set(true);
  }

  openEdit(budget: BudgetRow): void {
    this.editing.set(budget);
    this.formMonthly.set(budget.monthlyUsd);
    this.formSoft.set(budget.softPercent);
    this.formTeam.set(budget.teamId ?? '');
    this.formApp.set(budget.app ?? '');
    this.formHard.set(budget.hardLimit);
    this.formError.set(null);
    this.modalOpen.set(true);
  }

  save(): void {
    const monthly = Number(this.formMonthly());
    const soft = Number(this.formSoft());
    if (!Number.isFinite(monthly) || monthly < 0) {
      this.formError.set('Monthly limit must be zero or greater.');
      return;
    }
    if (!Number.isFinite(soft) || soft < 1 || soft > 100) {
      this.formError.set('Soft threshold must be between 1 and 100.');
      return;
    }

    const body: BudgetInput = {
      monthlyUsd: monthly,
      softPercent: soft,
      hardLimit: this.formHard(),
      teamId: this.formTeam().trim() || null,
      app: this.formApp().trim() || null,
    };

    this.saving.set(true);
    this.formError.set(null);
    const editing = this.editing();
    const request = editing ? this.api.updateBudget(editing.id, body) : this.api.createBudget(body);

    request.subscribe({
      next: () => {
        this.saving.set(false);
        this.modalOpen.set(false);
        this.load();
      },
      error: (error) => {
        this.formError.set(describeError(error));
        this.saving.set(false);
      },
    });
  }

  budgetLabel(budget: BudgetRow): string {
    if (budget.app) {
      return `App · ${budget.app}`;
    }
    if (budget.teamId) {
      return `Team · ${budget.teamId}`;
    }
    return 'Tenant-wide';
  }

  barWidth(budget: BudgetRow): number {
    return Math.min(100, Math.max(0, budget.usedPercent));
  }

  isWarn(budget: BudgetRow): boolean {
    return !this.isDanger(budget) && budget.usedPercent >= budget.softPercent;
  }

  isDanger(budget: BudgetRow): boolean {
    return budget.usedPercent >= 100;
  }

  progressBadge(budget: BudgetRow): string {
    if (this.isDanger(budget)) {
      return 'badge-danger';
    }
    if (this.isWarn(budget)) {
      return 'badge-warning';
    }
    return 'badge-success';
  }
}
